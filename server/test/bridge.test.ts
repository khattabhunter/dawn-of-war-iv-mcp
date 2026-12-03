import assert from 'node:assert/strict';
import { Duplex } from 'node:stream';
import { test } from 'node:test';
import {
  BridgeClient, BridgeError, MAX_DISCOVERY_BYTES, MAX_RESPONSE_BYTES, parseDiscovery,
} from '../src/bridge.js';

const token = '1a'.repeat(32);
const discovery = {
  protocolVersion: 1, processId: 1234, pipeName: '\\\\.\\pipe\\dow4-mcp-test-1234',
  token, startedAt: '2026-12-03T12:00:00Z',
};
const bytes = (value: unknown) => Buffer.from(JSON.stringify(value));
type Request = { version: number; id: string; token: string; method: string; params: Record<string, unknown> };

class FakeSocket extends Duplex {
  requests: Request[] = [];
  constructor(private readonly respond: (request: Request, socket: FakeSocket) => void) {
    super();
    queueMicrotask(() => this.emit('connect'));
  }
  override _read(): void {}
  override _write(chunk: Buffer, _encoding: BufferEncoding, callback: (error?: Error | null) => void): void {
    try {
      const request = JSON.parse(chunk.toString('utf8')) as Request;
      this.requests.push(request);
      callback();
      this.respond(request, this);
    } catch (error) { callback(error as Error); }
  }
}

function clientWith(respond: (request: Request, socket: FakeSocket) => void, timeoutMs = 500) {
  let connection: FakeSocket | undefined;
  const client = new BridgeClient({
    discoveryPath: 'test-only.json', timeoutMs,
    readDiscovery: async () => bytes(discovery),
    connect: (pipeName) => {
      assert.equal(pipeName, discovery.pipeName);
      connection = new FakeSocket(respond);
      return connection;
    },
  });
  return { client, socket: () => connection };
}

function success(request: Request, result: unknown) {
  return JSON.stringify({ version: 1, id: request.id, ok: true, result }) + '\n';
}

async function rejectsCode(operation: Promise<unknown>, code: string) {
  await assert.rejects(operation, (error: unknown) => error instanceof BridgeError && error.code === code);
}

test('only local, namespaced Windows pipes are accepted', () => {
  assert.equal(parseDiscovery(bytes(discovery)).pipeName, discovery.pipeName);
  for (const pipeName of ['\\\\remote\\pipe\\dow4-mcp-test', 'http://localhost:8000', '\\\\.\\pipe\\other-server', '\\\\.\\pipe\\dow4-mcp-test\\nested', '/tmp/dow4.sock']) {
    assert.throws(() => parseDiscovery(bytes({ ...discovery, pipeName })), BridgeError);
  }
});

test('invalid discovery never prints its credential', () => {
  for (const value of [{ ...discovery, protocolVersion: 2 }, { ...discovery, processId: -1 }, { ...discovery, startedAt: 'yesterday' }, { ...discovery, token: '' }]) {
    assert.throws(() => parseDiscovery(bytes(value)), (error: unknown) => error instanceof BridgeError && !error.message.includes(token));
  }
  assert.throws(() => parseDiscovery(Buffer.alloc(MAX_DISCOVERY_BYTES + 1)), BridgeError);
  assert.throws(() => parseDiscovery(Buffer.from([0xff, 0xfe])), BridgeError);
});

test('a bounded, authenticated JSONL request receives fragmented UTF-8 response', async () => {
  const { client, socket } = clientWith((request, connection) => {
    assert.equal(request.token, token);
    assert.equal(request.version, 1);
    assert.equal(request.method, 'game.state');
    assert.equal(connection.writableEnded, false, 'The client must keep its write side open until the response.');
    const response = Buffer.from(success(request, { label: 'Orks ✓', entities: [] }));
    const split = response.indexOf(Buffer.from('✓')) + 1;
    connection.push(response.subarray(0, split));
    setImmediate(() => connection.push(response.subarray(split)));
  });
  assert.deepEqual(await client.call('game.state'), { label: 'Orks ✓', entities: [] });
  assert.equal(socket()?.destroyed, true);
});

test('missing discovery is a clear unavailable result', async () => {
  const client = new BridgeClient({ readDiscovery: async () => { throw new Error('private path'); }, discoveryPath: 'missing' });
  await rejectsCode(client.call('bridge.status'), 'BRIDGE_NOT_FOUND');
});

for (const code of ['EPERM', 'EACCES']) {
  for (const delivery of ['socket event', 'synchronous connect']) {
    test(`${code} from ${delivery} explains account/elevation without leaking connection data or retrying`, async () => {
      const rawError = Object.assign(new Error(`${code}: connect ${discovery.pipeName}, credential=${token}`), { code });
      let connections = 0;
      let writes = 0;
      let socket: Duplex | undefined;
      const client = new BridgeClient({
        discoveryPath: 'test-only.json',
        readDiscovery: async () => bytes(discovery),
        connect: () => {
          connections++;
          if (delivery === 'synchronous connect') throw rawError;
          socket = new Duplex({ read() {}, write(_chunk, _encoding, callback) { writes++; callback(); } });
          queueMicrotask(() => socket?.emit('error', rawError));
          return socket;
        },
      });
      await assert.rejects(client.call('game.order', { kind: 'stop' }), (error: unknown) => {
        assert.ok(error instanceof BridgeError);
        assert.equal(error.code, 'BRIDGE_ACCESS_DENIED');
        assert.match(error.message, /same Windows account and elevation level/);
        assert.match(error.message, /prefer starting the game normally without administrator rights/);
        assert.equal(error.message.includes(discovery.pipeName), false);
        assert.equal(error.message.includes(token), false);
        return true;
      });
      assert.equal(connections, 1, 'A denied connection must not be retried automatically.');
      assert.equal(writes, 0, 'A denied connection must not dispatch the order.');
      if (socket) assert.equal(socket.destroyed, true);
    });
  }
}

test('other socket failures retain generic guidance and never forward raw errors', async () => {
  const { client, socket } = clientWith((_request, connection) => {
    connection.emit('error', Object.assign(new Error(`ECONNRESET ${discovery.pipeName} ${token}`), { code: 'ECONNRESET' }));
  });
  await assert.rejects(client.call('bridge.status'), (error: unknown) => {
    assert.ok(error instanceof BridgeError);
    assert.equal(error.code, 'BRIDGE_UNAVAILABLE');
    assert.equal(error.message, 'The local game bridge connection failed. Inspect fresh game state before retrying any order.');
    return true;
  });
  assert.equal(socket()?.requests.length, 1);
  assert.equal(socket()?.destroyed, true);
});

test('each request rereads discovery, permitting game-session replacement', async () => {
  let reads = 0;
  const client = new BridgeClient({ discoveryPath: 'test', readDiscovery: async () => { reads++; return bytes(discovery); }, connect: () => new FakeSocket((request, socket) => socket.push(success(request, { read: reads }))) });
  assert.deepEqual(await client.call('bridge.status'), { read: 1 });
  assert.deepEqual(await client.call('bridge.status'), { read: 2 });
});

test('all bridge calls are serialized for the single-listener plugin', async () => {
  let active = 0;
  let maximumActive = 0;
  const client = new BridgeClient({
    discoveryPath: 'test',
    readDiscovery: async () => bytes(discovery),
    connect: () => {
      active++;
      maximumActive = Math.max(maximumActive, active);
      return new FakeSocket((request, socket) => {
        setTimeout(() => { active--; socket.push(success(request, { method: request.method })); }, 10);
      });
    },
  });
  const results = await Promise.all(['bridge.status', 'game.state', 'game.events'].map(method => client.call(method)));
  assert.equal(maximumActive, 1);
  assert.deepEqual(results, [{ method: 'bridge.status' }, { method: 'game.state' }, { method: 'game.events' }]);
});

test('a cancelled queued request is never sent after its predecessor', async () => {
  const controller = new AbortController();
  const seen: string[] = [];
  const { client } = clientWith((request, socket) => {
    seen.push(request.method);
    setTimeout(() => socket.push(success(request, {})), 15);
  });
  const first = client.call('bridge.status');
  const cancelled = client.call('game.order', {}, controller.signal);
  controller.abort();
  await first;
  await rejectsCode(cancelled, 'CANCELLED');
  assert.deepEqual(seen, ['bridge.status']);
});

for (const [name, makeResponse] of [
  ['wrong response ID', (request: Request) => ({ version: 1, id: request.id + '-wrong', ok: true, result: {} })],
  ['wrong protocol version', (request: Request) => ({ version: 2, id: request.id, ok: true, result: {} })],
  ['missing result', (request: Request) => ({ version: 1, id: request.id, ok: true })],
  ['extra protocol properties', (request: Request) => ({ version: 1, id: request.id, ok: true, result: {}, debug: 'unexpected' })],
  ['oversized response ID', (_request: Request) => ({ version: 1, id: 'x'.repeat(129), ok: true, result: {} })],
] as const) {
  test(`rejects ${name}`, async () => {
    const { client } = clientWith((request, socket) => socket.push(JSON.stringify(makeResponse(request)) + '\n'));
    await rejectsCode(client.call('game.state'), 'BRIDGE_PROTOCOL_ERROR');
  });
}

test('malformed JSON and trailing second records fail closed', async () => {
  for (const response of ['not JSON\n', '{}\n{"extra":true}\n']) {
    const { client } = clientWith((_request, socket) => socket.push(response));
    await rejectsCode(client.call('game.state'), 'BRIDGE_PROTOCOL_ERROR');
  }
});

test('responses are byte limited before unbounded allocation or parsing', async () => {
  const { client, socket } = clientWith((_request, connection) => connection.push(Buffer.alloc(MAX_RESPONSE_BYTES + 1, 0x20)));
  await rejectsCode(client.call('game.state'), 'BRIDGE_RESPONSE_TOO_LARGE');
  assert.equal(socket()?.destroyed, true);
});

test('oversized requests do not open a socket', async () => {
  let connected = false;
  const client = new BridgeClient({ discoveryPath: 'test', readDiscovery: async () => bytes(discovery), connect: () => { connected = true; throw new Error(); } });
  await rejectsCode(client.call('game.order', { huge: 'x'.repeat(65_536) }), 'REQUEST_TOO_LARGE');
  assert.equal(connected, false);
});

test('bridge rejection is returned without exposing session token', async () => {
  const { client } = clientWith((request, socket) => socket.push(JSON.stringify({ version: 1, id: request.id, ok: false, error: { code: 'OFFLINE_ONLY', message: `Session ${token} is online` } }) + '\n'));
  await assert.rejects(client.call('game.order'), (error: unknown) => error instanceof BridgeError && error.code === 'BRIDGE_REJECTED' && error.bridgeCode === 'OFFLINE_ONLY' && !error.message.includes(token));
});

test('credential accidentally included in a successful result is suppressed', async () => {
  const { client } = clientWith((request, socket) => socket.push(success(request, { accidentallyLogged: token })));
  await rejectsCode(client.call('bridge.status'), 'BRIDGE_PROTOCOL_ERROR');
});

test('timeout destroys the connection and never resends the order', async () => {
  const { client, socket } = clientWith(() => {}, 30);
  await assert.rejects(client.call('game.order', { kind: 'stop' }), (error: unknown) => error instanceof BridgeError && error.code === 'BRIDGE_TIMEOUT' && error.message.includes('may already have taken effect'));
  assert.equal(socket()?.requests.length, 1);
  assert.equal(socket()?.destroyed, true);
});

test('cancellation before dispatch makes no connection', async () => {
  const abort = new AbortController();
  abort.abort();
  const { client, socket } = clientWith(() => {});
  await rejectsCode(client.call('game.order', {}, abort.signal), 'CANCELLED');
  assert.equal(socket(), undefined);
});

test('cancellation after dispatch preserves uncertain-outcome warning', async () => {
  const abort = new AbortController();
  const { client, socket } = clientWith(() => abort.abort());
  await assert.rejects(client.call('game.order', {}, abort.signal), (error: unknown) => error instanceof BridgeError && error.code === 'CANCELLED' && error.message.includes('may already have taken effect'));
  assert.equal(socket()?.requests.length, 1);
});

test('EOF before complete JSONL response is not success', async () => {
  const { client } = clientWith((_request, socket) => socket.push(null));
  await rejectsCode(client.call('game.state'), 'BRIDGE_PROTOCOL_ERROR');
});
