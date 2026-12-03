import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { createServer, type Socket } from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { test } from 'node:test';
import { Client } from '@modelcontextprotocol/sdk/client/index.js';
import { StdioClientTransport } from '@modelcontextprotocol/sdk/client/stdio.js';
import { VERSION } from '../src/server.js';

const root = fileURLToPath(new URL('../', import.meta.url));
const cliArgs = ['--import', 'tsx', 'src/index.ts'];

test('CLI help and version are deterministic and reject unknown flags', () => {
  const version = spawnSync(process.execPath, [...cliArgs, '--version'], { cwd: root, encoding: 'utf8' });
  assert.equal(version.status, 0, version.stderr);
  assert.equal(version.stdout, VERSION + '\n');
  const help = spawnSync(process.execPath, [...cliArgs, '--help'], { cwd: root, encoding: 'utf8' });
  assert.equal(help.status, 0, help.stderr);
  assert.match(help.stdout, /DOW4_MCP_BRIDGE_FILE/);
  const invalid = spawnSync(process.execPath, [...cliArgs, '--anything'], { cwd: root, encoding: 'utf8' });
  assert.equal(invalid.status, 2);
  assert.equal(invalid.stdout, '');
});

test('CLI check exits with a clear unavailable result when bridge is missing', async () => {
  const temp = await mkdtemp(path.join(os.tmpdir(), 'dow4-mcp-cli-test-'));
  try {
    const output = spawnSync(process.execPath, [...cliArgs, '--check'], {
      cwd: root, encoding: 'utf8', env: { ...process.env, DOW4_MCP_BRIDGE_FILE: path.join(temp, 'absent.json') },
    });
    assert.equal(output.status, 1);
    assert.equal(output.stdout, '');
    assert.match(output.stderr, /^BRIDGE_NOT_FOUND:/);
  } finally { await rm(temp, { recursive: true, force: true }); }
});

test('actual stdio MCP subprocess talks to authenticated native Windows named pipe', { skip: process.platform !== 'win32', timeout: 15_000 }, async () => {
  const temp = await mkdtemp(path.join(os.tmpdir(), 'dow4-mcp-pipe-test-'));
  const discoveryFile = path.join(temp, 'bridge.json');
  const token = 'ab'.repeat(32);
  const pipeName = '\\\\.\\pipe\\dow4-mcp-test-' + randomUUID();
  const requests: { method: string; params: Record<string, unknown> }[] = [];
  const sockets = new Set<Socket>();
  const pipe = createServer(socket => {
    sockets.add(socket);
    socket.on('close', () => sockets.delete(socket));
    let buffer = '';
    socket.on('data', chunk => {
      buffer += chunk.toString('utf8');
      if (buffer.length > 65_536) { socket.destroy(); return; }
      if (!buffer.includes('\n')) return;
      const request = JSON.parse(buffer.slice(0, buffer.indexOf('\n')));
      assert.equal(request.token, token);
      assert.equal(request.version, 1);
      requests.push(request);
      let result: unknown;
      if (request.method === 'bridge.capabilities') {
        result = { methods: ['bridge.status', 'bridge.capabilities', 'game.state', 'game.order'], supportedOrderKinds: ['stop'], source: 'test fixture only' };
      } else if (request.method === 'bridge.status') result = { running: true, source: 'test fixture only' };
      else if (request.method === 'game.order') result = { accepted: true, execution: 'queued', orderId: 'fixture-order-1' };
      else result = { battleGeneration: 1, units: [], source: 'test fixture only' };
      socket.end(JSON.stringify({ version: 1, id: request.id, ok: true, result }) + '\n');
    });
  });
  await new Promise<void>((resolve, reject) => { pipe.once('error', reject); pipe.listen(pipeName, resolve); });
  await writeFile(discoveryFile, JSON.stringify({ protocolVersion: 1, processId: process.pid, pipeName, token, startedAt: new Date().toISOString() }));
  const transport = new StdioClientTransport({
    command: process.execPath, args: cliArgs, cwd: root,
    env: { DOW4_MCP_BRIDGE_FILE: discoveryFile }, stderr: 'pipe',
  });
  const client = new Client({ name: 'native-pipe-test', version: '1.0.0' });
  let stderr = '';
  try {
    await client.connect(transport);
    transport.stderr?.on('data', chunk => { stderr += chunk.toString(); });
    const initialTools = await client.listTools();
    assert.equal(initialTools.tools.length, 2);
    const caps = await client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    assert.equal(caps.isError, undefined);
    assert.ok((await client.listTools()).tools.some(tool => tool.name === 'dow4_issue_order'));
    const response = await client.callTool({ name: 'dow4_issue_order', arguments: { kind: 'stop', entityIds: [5], expectedBattleGeneration: 1 } });
    const content = response.content as { type: string; text: string }[];
    const body = JSON.parse(content[0]!.text);
    assert.equal(body.result.execution, 'queued');
    assert.equal(body.state.battleGeneration, 1);
    assert.equal(requests.filter(r => r.method === 'game.order').length, 1);
    assert.ok(!JSON.stringify(response).includes(token));
    assert.equal(stderr, '');
  } finally {
    await client.close();
    for (const socket of sockets) socket.destroy();
    await new Promise<void>(resolve => pipe.close(() => resolve()));
    await rm(temp, { recursive: true, force: true });
  }
});
