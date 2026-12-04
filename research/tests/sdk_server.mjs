// Real production MCP server + official SDK transport; fake bridge only.
// No discovery file, named pipe, game process, or network is accessed.
import { createGameServer } from '../../server/dist/server.js';
import { StdioServerTransport } from '../../server/node_modules/@modelcontextprotocol/sdk/dist/esm/server/stdio.js';

let tick = 1;
const bridge = {
  async call(method, args) {
    if (method === 'bridge.capabilities') return {
      methods: ['game.state', 'game.entities', 'game.observe', 'game.order'],
      supportedOrderKinds: ['stop'],
    };
    if (method === 'bridge.status') return { fixture: true };
    const state = { available: true, battleGeneration: 1, tick: tick++, capturedAt: '2026-01-01T00:00:00Z' };
    if (method === 'game.state') return state;
    if (method === 'game.entities') return { ...state, owner: args.owner, entities: [], truncated: false };
    if (method === 'game.observe') return { ...state, state, entities: [], source: 'native-fixture', schemaVersion: 1 };
    if (method === 'game.order') return { queued: true, battleGeneration: 1, issuedAtTick: tick++ };
    throw new Error('Unexpected fake bridge method');
  },
};
const { server } = createGameServer(bridge);
await server.connect(new StdioServerTransport());
process.stdin.on('end', () => { void server.close(); });
