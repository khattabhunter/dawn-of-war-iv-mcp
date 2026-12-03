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
  stateError = false;
  async call(method: string, params: JsonObject = {}): Promise<unknown> {
    this.requests.push({ method, params });
    if (method === 'bridge.capabilities') return { methods: this.methods, supportedOrderKinds: this.supportedOrderKinds, source: 'test fixture' };
    if (method === 'bridge.status') return { connected: true, source: 'test fixture' };
    if (!this.methods.includes(method)) throw new BridgeError('BRIDGE_REJECTED', 'Unsupported method', 'UNSUPPORTED_METHOD');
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
