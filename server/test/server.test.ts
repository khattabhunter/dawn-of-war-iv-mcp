import assert from 'node:assert/strict';
import { test } from 'node:test';
import { Client } from '@modelcontextprotocol/sdk/client/index.js';
import { InMemoryTransport } from '@modelcontextprotocol/sdk/inMemory.js';
import { BridgeError, type BridgeTransport, type JsonObject } from '../src/bridge.js';
import { createGameServer } from '../src/server.js';

class TestBridge implements BridgeTransport {
  methods = ['bridge.status', 'bridge.capabilities', 'game.state', 'game.entities', 'game.events'];
  supportedOrderKinds = ['move', 'attack_move', 'attack', 'stop'];
  requests: { method: string; params: JsonObject }[] = [];
  results = new Map<string, unknown>();
  stateError = false;
  async call(method: string, params: JsonObject = {}): Promise<unknown> {
    this.requests.push({ method, params });
    if (method === 'bridge.capabilities') return { methods: this.methods, supportedOrderKinds: this.supportedOrderKinds, source: 'test fixture' };
    if (method === 'bridge.status') return { connected: true, source: 'test fixture' };
    if (!this.methods.includes(method)) throw new BridgeError('BRIDGE_REJECTED', 'Unsupported method', 'UNSUPPORTED_METHOD');
    if (this.results.has(method)) return this.results.get(method);
    if (method === 'game.state') {
      if (this.stateError) throw new BridgeError('BRIDGE_UNAVAILABLE', 'Fixture state unavailable.');
      return { battleGeneration: 7, source: 'test fixture', tick: 4 };
    }
    if (method === 'game.entities') return { entities: [{ id: 12, owner: 'local' }], ...params };
    if (method === 'game.events') return { events: [], ...params };
    return { accepted: true, execution: 'queued', ...params };
  }
}

async function connect(bridge = new TestBridge()) {
  const service = createGameServer(bridge);
  const client = new Client({ name: 'dow4-test-client', version: '1.0.0' });
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  await service.server.connect(serverTransport);
  await client.connect(clientTransport);
  return { client, bridge, service, close: async () => { await client.close(); await service.server.close(); } };
}

function payload(response: { content?: unknown }): Record<string, any> {
  const content = response.content as { type: string; text: string }[];
  return JSON.parse(content[0]!.text);
}

test('real MCP handshake advertises only bootstrap tools before bridge discovery', async () => {
  const fixture = await connect();
  try {
    assert.equal(fixture.client.getServerVersion()?.name, 'dow4-mcp');
    const tools = (await fixture.client.listTools()).tools;
    assert.deepEqual(tools.map(t => t.name).sort(), ['dow4_get_capabilities', 'dow4_status']);
    assert.ok(tools.every(t => t.annotations?.readOnlyHint));
  } finally { await fixture.close(); }
});

test('capability discovery exposes only supported tools and revokes removed methods', async () => {
  const fixture = await connect();
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    let names = (await fixture.client.listTools()).tools.map(t => t.name);
    assert.ok(names.includes('dow4_get_state'));
    assert.ok(!names.includes('dow4_issue_order'));
    fixture.bridge.methods = ['bridge.status', 'bridge.capabilities'];
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    names = (await fixture.client.listTools()).tools.map(t => t.name);
    assert.deepEqual(names.sort(), ['dow4_get_capabilities', 'dow4_status']);
  } finally { await fixture.close(); }
});

test('read tools apply defaults, return structured content, and query fresh bridge state', async () => {
  const fixture = await connect();
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    const response = await fixture.client.callTool({ name: 'dow4_list_entities', arguments: {} });
    assert.equal(response.isError, undefined);
    assert.deepEqual(payload(response), { entities: [{ id: 12, owner: 'local' }], owner: 'local', limit: 100 });
    assert.deepEqual(response.structuredContent, payload(response));
    const tail = fixture.bridge.requests.slice(-2);
    assert.deepEqual(tail.map(r => r.method), ['bridge.capabilities', 'game.entities']);
  } finally { await fixture.close(); }
});

test('invalid bounded inputs never reach the bridge action', async () => {
  const fixture = await connect();
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    for (const args of [{ limit: 201 }, { owner: 'all' }, { limit: 0 }, { unknown: true }]) {
      const before = fixture.bridge.requests.length;
      const response = await fixture.client.callTool({ name: 'dow4_list_entities', arguments: args });
      assert.equal(response.isError, true);
      assert.equal(fixture.bridge.requests.length, before);
    }
  } finally { await fixture.close(); }
});

test('mutation tool preserves generation guard and queued acknowledgement with fresh state', async () => {
  const fixture = await connect();
  fixture.bridge.methods.push('game.order');
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    const tool = (await fixture.client.listTools()).tools.find(t => t.name === 'dow4_issue_order')!;
    assert.equal(tool.annotations?.readOnlyHint, false);
    assert.equal(tool.annotations?.destructiveHint, true);
    assert.equal(tool.annotations?.idempotentHint, false);
    const response = await fixture.client.callTool({ name: 'dow4_issue_order', arguments: { kind: 'move', entityIds: [12], position: { x: 1, y: 2 }, expectedBattleGeneration: 7 } });
    assert.equal(response.isError, undefined);
    const body = payload(response);
    assert.equal(body.result.execution, 'queued');
    assert.equal(body.result.expectedBattleGeneration, 7);
    assert.equal(body.state.battleGeneration, 7);
    assert.equal(fixture.bridge.requests.filter(r => r.method === 'game.order').length, 1);
  } finally { await fixture.close(); }
});

test('order schemas reject mismatched targets, duplicate entities, and excess IDs', async () => {
  const fixture = await connect();
  fixture.bridge.methods.push('game.order');
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    for (const arguments_ of [
      { kind: 'move', entityIds: [1] },
      { kind: 'attack', entityIds: [1] },
      { kind: 'stop', entityIds: [1], position: { x: 1, y: 1 } },
      { kind: 'move', entityIds: [1], position: { x: 1, y: 0, z: 1 } },
      { kind: 'stop', entityIds: [1, '1'] },
      { kind: 'stop', entityIds: [] },
      { kind: 'stop', entityIds: Array.from({ length: 65 }, (_, i) => i) },
      { kind: 'stop', entityIds: [-1] },
      { kind: 'stop', entityIds: [1], expectedBattleGeneration: -1 },
    ]) {
      const before = fixture.bridge.requests.filter(r => r.method === 'game.order').length;
      const response = await fixture.client.callTool({ name: 'dow4_issue_order', arguments: arguments_ });
      assert.equal(response.isError, true);
      assert.equal(fixture.bridge.requests.filter(r => r.method === 'game.order').length, before);
    }
  } finally { await fixture.close(); }
});

test('advertised command method still rejects unsupported order kinds', async () => {
  const fixture = await connect();
  fixture.bridge.methods.push('game.order');
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    const response = await fixture.client.callTool({ name: 'dow4_issue_order', arguments: { kind: 'retreat', entityIds: [12] } });
    assert.equal(response.isError, true);
    assert.equal(payload(response).error.code, 'UNSUPPORTED_METHOD');
    assert.equal(fixture.bridge.requests.filter(r => r.method === 'game.order').length, 0);
  } finally { await fixture.close(); }
});

test('capability revocation between tools/list and call prevents dispatch', async () => {
  const fixture = await connect();
  fixture.bridge.methods.push('game.order');
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    fixture.bridge.methods = fixture.bridge.methods.filter(m => m !== 'game.order');
    const response = await fixture.client.callTool({ name: 'dow4_issue_order', arguments: { kind: 'stop', entityIds: [12] } });
    assert.equal(response.isError, true);
    assert.equal(fixture.bridge.requests.filter(r => r.method === 'game.order').length, 0);
  } finally { await fixture.close(); }
});

test('state failure after command does not hide accepted command or retry it', async () => {
  const fixture = await connect();
  fixture.bridge.methods.push('game.order');
  fixture.bridge.stateError = true;
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    const response = await fixture.client.callTool({ name: 'dow4_issue_order', arguments: { kind: 'stop', entityIds: [12] } });
    assert.equal(response.isError, undefined);
    assert.equal(payload(response).result.accepted, true);
    assert.equal(payload(response).state, null);
    assert.equal(payload(response).stateError.code, 'BRIDGE_UNAVAILABLE');
    assert.equal(fixture.bridge.requests.filter(r => r.method === 'game.order').length, 1);
  } finally { await fixture.close(); }
});

test('simultaneous mutations are dispatched sequentially', async () => {
  const fixture = await connect();
  fixture.bridge.methods.push('game.order');
  const original = fixture.bridge.call.bind(fixture.bridge);
  let concurrent = 0;
  let maxConcurrent = 0;
  fixture.bridge.call = async (method, params) => {
    if (method !== 'game.order') return original(method, params);
    concurrent++;
    maxConcurrent = Math.max(maxConcurrent, concurrent);
    await new Promise(resolve => setTimeout(resolve, 15));
    const value = await original(method, params);
    concurrent--;
    return value;
  };
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    await Promise.all([1, 2, 3].map(id => fixture.client.callTool({ name: 'dow4_issue_order', arguments: { kind: 'stop', entityIds: [id] } })));
    assert.equal(maxConcurrent, 1);
    assert.equal(fixture.bridge.requests.filter(r => r.method === 'game.order').length, 3);
  } finally { await fixture.close(); }
});

test('invalid capability reply revokes tools and reports protocol error', async () => {
  const fixture = await connect();
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    fixture.bridge.call = async () => ({ methods: 'everything' });
    const response = await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    assert.equal(response.isError, true);
    assert.equal(payload(response).error.code, 'BRIDGE_PROTOCOL_ERROR');
    assert.deepEqual((await fixture.client.listTools()).tools.map(t => t.name).sort(), ['dow4_get_capabilities', 'dow4_status']);
  } finally { await fixture.close(); }
});

const expandedMethods = [
  ['dow4_inspect_entity', 'game.inspect_entity'],
  ['dow4_get_map', 'game.map'],
  ['dow4_observe', 'game.observe'],
  ['dow4_get_actions', 'game.actions'],
  ['dow4_perform_action', 'game.perform_action'],
] as const;
const actionId = '0123456789abcdef0123456789abcdef';

test('expanded observation and action tools stay hidden unless their exact native methods are advertised', async () => {
  const fixture = await connect();
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    assert.ok((await fixture.client.listTools()).tools.every(tool => !expandedMethods.some(([name]) => name === tool.name)));
    fixture.bridge.methods.push(...expandedMethods.map(([, method]) => method), 'game.unknown_future_method');
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    const tools = (await fixture.client.listTools()).tools;
    for (const [name] of expandedMethods) {
      const tool = tools.find(item => item.name === name)!;
      assert.ok(tool, name);
      const mutates = name === 'dow4_perform_action';
      assert.equal(tool.annotations?.readOnlyHint, !mutates);
      assert.equal(tool.annotations?.destructiveHint, mutates);
      assert.equal(tool.annotations?.idempotentHint, !mutates);
    }
    assert.ok(!tools.some(tool => tool.name.includes('unknown_future_method')));
    assert.ok(!tools.some(tool => tool.name === 'dow4_step'), 'Native observation support must not implicitly enable stepping.');
    fixture.bridge.methods = ['bridge.status', 'bridge.capabilities'];
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    assert.deepEqual((await fixture.client.listTools()).tools.map(tool => tool.name).sort(), ['dow4_get_capabilities', 'dow4_status']);
  } finally { await fixture.close(); }
});

test('observe sends one bounded native snapshot request and preserves provenance, nulls, and truncation', async () => {
  const fixture = await connect();
  fixture.bridge.methods.push('game.observe');
  const nativeSnapshot = {
    schemaVersion: 1, source: 'native', battleGeneration: 7, tick: 45,
    capturedAt: '2026-12-04T12:00:00Z', perspective: 'local-player', visibilityPolicy: 'owned-or-currently-visible',
    state: { resources: { power: 100 } },
    entities: [{ id: 12, health: null, unavailableFields: ['health'], position: { x: 5, y: 9 } }],
    map: { bounds: null, unavailableFields: ['bounds'] }, truncated: true,
  };
  fixture.bridge.results.set('game.observe', nativeSnapshot);
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    const before = fixture.bridge.requests.length;
    const response = await fixture.client.callTool({ name: 'dow4_observe', arguments: { expectedBattleGeneration: 7 } });
    assert.equal(response.isError, undefined);
    assert.deepEqual(payload(response), nativeSnapshot);
    assert.deepEqual(response.structuredContent, nativeSnapshot);
    assert.deepEqual(fixture.bridge.requests.slice(before), [
      { method: 'bridge.capabilities', params: {} },
      { method: 'game.observe', params: { owner: 'local', limit: 32, includeDetails: true, includeMap: true, expectedBattleGeneration: 7 } },
    ]);
    await fixture.client.callTool({ name: 'dow4_observe', arguments: { owner: 'visible', limit: 200, includeDetails: false, includeMap: false } });
    assert.deepEqual(fixture.bridge.requests.at(-1)?.params, { owner: 'visible', limit: 200, includeDetails: false, includeMap: false });
  } finally { await fixture.close(); }
});

test('inspection, map, and action discovery forward native identifiers and optional generation guards', async () => {
  const fixture = await connect();
  fixture.bridge.methods.push('game.inspect_entity', 'game.map', 'game.actions');
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    for (const [name, method, args, expected] of [
      ['dow4_inspect_entity', 'game.inspect_entity', { entityId: 12, expectedBattleGeneration: 7 }, { entityId: 12, expectedBattleGeneration: 7 }],
      ['dow4_get_map', 'game.map', { expectedBattleGeneration: 7 }, { expectedBattleGeneration: 7 }],
      ['dow4_get_actions', 'game.actions', { entityId: 12 }, { entityId: 12, limit: 64 }],
      ['dow4_get_actions', 'game.actions', { entityId: 12, limit: 256, expectedBattleGeneration: 7 }, { entityId: 12, limit: 256, expectedBattleGeneration: 7 }],
    ] as const) {
      const response = await fixture.client.callTool({ name, arguments: args });
      assert.equal(response.isError, undefined);
      assert.deepEqual(fixture.bridge.requests.at(-1), { method, params: expected });
    }
  } finally { await fixture.close(); }
});

test('expanded tools reject invalid IDs, limits, targets, unbounded handles, and unknown arguments before bridge access', async () => {
  const fixture = await connect();
  fixture.bridge.methods.push(...expandedMethods.map(([, method]) => method));
  const validAction = { actionId, expectedBattleGeneration: 7 };
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    for (const [name, args] of [
      ['dow4_inspect_entity', {}],
      ['dow4_inspect_entity', { entityId: '12' }],
      ['dow4_inspect_entity', { entityId: -1 }],
      ['dow4_inspect_entity', { entityId: 0x8000_0000 }],
      ['dow4_get_map', { revealHidden: true }],
      ['dow4_get_map', { expectedBattleGeneration: -1 }],
      ['dow4_observe', { owner: 'all' }],
      ['dow4_observe', { limit: 201 }],
      ['dow4_observe', { limit: 0 }],
      ['dow4_observe', { includeDetails: 'yes' }],
      ['dow4_get_actions', {}],
      ['dow4_get_actions', { entityId: 12, limit: 257 }],
      ['dow4_get_actions', { entityId: 12, limit: 0 }],
      ['dow4_perform_action', { actionId }],
      ['dow4_perform_action', { ...validAction, actionId: 'native-option-name' }],
      ['dow4_perform_action', { ...validAction, actionId: 'a'.repeat(33) }],
      ['dow4_perform_action', { ...validAction, expectedBattleGeneration: -1 }],
      ['dow4_perform_action', { ...validAction, entityIds: [12] }],
      ['dow4_perform_action', { ...validAction, targetId: '13' }],
      ['dow4_perform_action', { ...validAction, position: { x: 1, y: 2, z: 3 } }],
      ['dow4_perform_action', { ...validAction, position: { x: 100_001, y: 0 } }],
      ['dow4_perform_action', { ...validAction, direction: { x: 0 } }],
      ['dow4_perform_action', { ...validAction, script: 'arbitrary native call' }],
    ] as const) {
      const before = fixture.bridge.requests.length;
      const response = await fixture.client.callTool({ name, arguments: args });
      assert.equal(response.isError, true, name + ' ' + JSON.stringify(args));
      assert.equal(fixture.bridge.requests.length, before, 'Invalid input must not even refresh capabilities.');
    }
  } finally { await fixture.close(); }
});

test('perform_action preserves bound handle and targeting, returns native acknowledgement once, and reads fresh state', async () => {
  const fixture = await connect();
  fixture.bridge.methods.push('game.perform_action');
  const args = { actionId, expectedBattleGeneration: 7, targetId: 15, position: { x: 2, y: 3 }, direction: { x: 1, y: 0 } };
  const acknowledgement = { status: 'queued', actionId, kind: 'ability', consumed: true };
  fixture.bridge.results.set('game.perform_action', acknowledgement);
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    const before = fixture.bridge.requests.length;
    const response = await fixture.client.callTool({ name: 'dow4_perform_action', arguments: args });
    assert.equal(response.isError, undefined);
    assert.deepEqual(payload(response), { result: acknowledgement, state: { battleGeneration: 7, source: 'test fixture', tick: 4 } });
    assert.deepEqual(fixture.bridge.requests.slice(before), [
      { method: 'bridge.capabilities', params: {} },
      { method: 'game.perform_action', params: args },
      { method: 'game.state', params: {} },
    ]);
  } finally { await fixture.close(); }
});

test('native action expiry/visibility rejection is preserved without a retry or invented success', async () => {
  const fixture = await connect();
  fixture.bridge.methods.push('game.perform_action', 'game.inspect_entity');
  const original = fixture.bridge.call.bind(fixture.bridge);
  fixture.bridge.call = async (method, params) => {
    if (method === 'game.perform_action' || method === 'game.inspect_entity') {
      fixture.bridge.requests.push({ method, params: params ?? {} });
      throw new BridgeError('BRIDGE_REJECTED', 'Native fixture rejection.', method === 'game.perform_action' ? 'ACTION_EXPIRED' : 'ENTITY_NOT_VISIBLE');
    }
    return original(method, params);
  };
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    for (const [name, method, args, code] of [
      ['dow4_perform_action', 'game.perform_action', { actionId, expectedBattleGeneration: 7 }, 'ACTION_EXPIRED'],
      ['dow4_inspect_entity', 'game.inspect_entity', { entityId: 15 }, 'ENTITY_NOT_VISIBLE'],
    ] as const) {
      const response = await fixture.client.callTool({ name, arguments: args });
      assert.equal(response.isError, true);
      assert.equal(payload(response).error.bridgeCode, code);
      assert.equal(fixture.bridge.requests.filter(request => request.method === method).length, 1);
    }
    assert.equal(fixture.bridge.requests.filter(request => request.method === 'game.state').length, 0);
  } finally { await fixture.close(); }
});

test('perform_action shares the existing order mutation queue and respects capability revocation at dispatch', async () => {
  const fixture = await connect();
  fixture.bridge.methods.push('game.order', 'game.perform_action');
  const original = fixture.bridge.call.bind(fixture.bridge);
  const sequence: string[] = [];
  fixture.bridge.call = async (method, params) => {
    if (method !== 'game.order') return original(method, params);
    sequence.push('order-start');
    await new Promise(resolve => setTimeout(resolve, 15));
    fixture.bridge.methods = fixture.bridge.methods.filter(value => value !== 'game.perform_action');
    const response = await original(method, params);
    sequence.push('order-end');
    return response;
  };
  try {
    await fixture.client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    const order = fixture.client.callTool({ name: 'dow4_issue_order', arguments: { kind: 'stop', entityIds: [12] } });
    const action = fixture.client.callTool({ name: 'dow4_perform_action', arguments: { actionId, expectedBattleGeneration: 7 } });
    const [orderResult, actionResult] = await Promise.all([order, action]);
    assert.equal(orderResult.isError, undefined);
    assert.equal(actionResult.isError, true);
    assert.equal(payload(actionResult).error.code, 'UNSUPPORTED_METHOD');
    assert.deepEqual(sequence, ['order-start', 'order-end']);
    assert.equal(fixture.bridge.requests.filter(request => request.method === 'game.perform_action').length, 0);
  } finally { await fixture.close(); }
});
