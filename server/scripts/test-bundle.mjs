import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtemp, copyFile, rm, readFile, writeFile } from 'node:fs/promises';
import { createServer } from 'node:net';
import { randomUUID } from 'node:crypto';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { Client } from '@modelcontextprotocol/sdk/client/index.js';
import { StdioClientTransport } from '@modelcontextprotocol/sdk/client/stdio.js';

const root = fileURLToPath(new URL('../', import.meta.url));
const packageInfo = JSON.parse(await readFile(path.join(root, 'package.json'), 'utf8'));
const temp = await mkdtemp(path.join(os.tmpdir(), 'dow4-mcp-isolated-bundle-'));
const entry = path.join(temp, 'dow4-mcp.cjs');
const discoveryFile = path.join(temp, 'bridge.json');
let pipe;
let client;
const requests = [];
const sockets = new Set();
try {
  // Child runs outside this repository with no node_modules or npm install.
  await copyFile(path.join(root, 'bundle/dow4-mcp.cjs'), entry);
  const version = spawnSync(process.execPath, [entry, '--version'], { cwd: temp, encoding: 'utf8', env: { ...process.env, NODE_PATH: '' } });
  assert.equal(version.status, 0, version.stderr);
  assert.equal(version.stdout, packageInfo.version + '\n');
  const help = spawnSync(process.execPath, [entry, '--help'], { cwd: temp, encoding: 'utf8', env: { ...process.env, NODE_PATH: '' } });
  assert.equal(help.status, 0, help.stderr);
  assert.match(help.stdout, /DOW4_MCP_BRIDGE_FILE/);

  if (process.platform === 'win32') {
    const token = 'cd'.repeat(32);
    const pipeName = '\\\\.\\pipe\\dow4-mcp-bundle-test-' + randomUUID();
    pipe = createServer(socket => {
      sockets.add(socket);
      socket.on('close', () => sockets.delete(socket));
      let pending = '';
      socket.on('data', chunk => {
        pending += chunk.toString('utf8');
        if (!pending.includes('\n')) return;
        const request = JSON.parse(pending.slice(0, pending.indexOf('\n')));
        assert.equal(request.token, token);
        requests.push(request);
        let result;
        if (request.method === 'bridge.capabilities') {
          result = { methods: ['bridge.status', 'bridge.capabilities', 'game.state', 'game.observe', 'game.actions', 'game.perform_action'], source: 'bundle test fixture' };
        } else if (request.method === 'game.observe') {
          result = { fixture: true, schemaVersion: 1, source: 'bundle test fixture', battleGeneration: 1, tick: 10, entities: [{ id: 12, health: null }], unavailableFields: ['entities.health'] };
        } else if (request.method === 'game.actions') {
          result = { fixture: true, battleGeneration: 1, actions: [{ actionId: '0123456789abcdef0123456789abcdef', kind: 'produce', available: true }] };
        } else if (request.method === 'game.perform_action') {
          result = { fixture: true, status: 'queued', actionId: request.params.actionId };
        } else result = { fixture: true, battleGeneration: 1, source: 'bundle test fixture' };
        socket.end(JSON.stringify({ version: 1, id: request.id, ok: true, result }) + '\n');
      });
    });
    await new Promise((resolve, reject) => { pipe.once('error', reject); pipe.listen(pipeName, resolve); });
    await writeFile(discoveryFile, JSON.stringify({ protocolVersion: 1, processId: process.pid, pipeName, token, startedAt: new Date().toISOString() }));
  }

  const transport = new StdioClientTransport({ command: process.execPath, args: [entry], cwd: temp, env: { DOW4_MCP_BRIDGE_FILE: discoveryFile, NODE_PATH: '' }, stderr: 'pipe' });
  client = new Client({ name: 'isolated-bundle-test', version: '1.0.0' });
  await client.connect(transport);
  assert.equal(client.getServerVersion().version, packageInfo.version);
  assert.deepEqual((await client.listTools()).tools.map(t => t.name).sort(), ['dow4_get_capabilities', 'dow4_status']);
  const status = await client.callTool({ name: 'dow4_status', arguments: {} });
  if (process.platform === 'win32') {
    assert.equal(status.isError, undefined);
    const capabilities = await client.callTool({ name: 'dow4_get_capabilities', arguments: {} });
    assert.equal(capabilities.isError, undefined);
    assert.ok((await client.listTools()).tools.some(t => t.name === 'dow4_get_state'));
    const state = await client.callTool({ name: 'dow4_get_state', arguments: {} });
    assert.equal(state.isError, undefined);
    assert.equal(JSON.parse(state.content[0].text).source, 'bundle test fixture');
    const observation = await client.callTool({ name: 'dow4_observe', arguments: { limit: 8, expectedBattleGeneration: 1 } });
    assert.equal(observation.isError, undefined);
    assert.equal(observation.structuredContent.tick, 10);
    assert.equal(observation.structuredContent.entities[0].health, null);
    assert.deepEqual(requests.find(request => request.method === 'game.observe').params, { owner: 'local', limit: 8, includeDetails: true, includeMap: true, expectedBattleGeneration: 1 });
    const actions = await client.callTool({ name: 'dow4_get_actions', arguments: { entityId: 12 } });
    assert.equal(actions.isError, undefined);
    assert.deepEqual(requests.find(request => request.method === 'game.actions').params, { entityId: 12, limit: 64 });
    const performed = await client.callTool({ name: 'dow4_perform_action', arguments: { actionId: actions.structuredContent.actions[0].actionId, expectedBattleGeneration: 1 } });
    assert.equal(performed.isError, undefined);
    assert.equal(performed.structuredContent.result.status, 'queued');
    assert.equal(performed.structuredContent.state.battleGeneration, 1);
    assert.equal(requests.filter(request => request.method === 'game.perform_action').length, 1);
  } else assert.equal(status.isError, true);
  process.stdout.write('PASS isolated bundle: no node_modules; CLI version/help; MCP initialize/list/call' + (pipe ? '; native Windows pipe; bounded observations and handle-based action fixture.' : '; missing bridge fails clearly.') + '\n');
} finally {
  if (client) await client.close();
  for (const socket of sockets) socket.destroy();
  if (pipe) await new Promise(resolve => pipe.close(() => resolve()));
  await rm(temp, { recursive: true, force: true });
}
