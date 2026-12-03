#!/usr/bin/env node
import { StdioServerTransport } from '@modelcontextprotocol/sdk/server/stdio.js';
import { BridgeClient, BridgeError } from './bridge.js';
import { createGameServer, VERSION } from './server.js';

const help = `Dawn of War IV MCP server ${VERSION}

Usage: dow4-mcp [--help | --version | --check]

Without arguments, serves MCP over stdin/stdout. Install the game bridge
first, then call dow4_get_capabilities to discover supported game tools.
No web listener, memory-edit endpoint, or simulated game mode is provided.

--check    Read the local bridge status once and exit (1 on failure).
--version  Print the server version.
--help     Show this message.

Environment:
  DOW4_MCP_BRIDGE_FILE  Optional local discovery JSON path.
  Default: %LOCALAPPDATA%/DoW4Mcp/bridge.json
`;

async function main(): Promise<void> {
  const args = process.argv.slice(2);
  if (args.length > 1 || (args.length === 1 && !['--help', '--version', '--check'].includes(args[0]!))) {
    process.stderr.write('Unknown arguments. Run with --help.\n');
    process.exitCode = 2;
    return;
  }
  if (args[0] === '--help') { process.stdout.write(help); return; }
  if (args[0] === '--version') { process.stdout.write(`${VERSION}\n`); return; }
  const bridge = new BridgeClient();
  if (args[0] === '--check') {
    const status = await bridge.call('bridge.status');
    process.stdout.write(`${JSON.stringify(status, null, 2)}\n`);
    return;
  }
  const { server } = createGameServer(bridge);
  const transport = new StdioServerTransport(process.stdin, process.stdout, { maxBufferSize: 128 * 1024 });
  // stdout is exclusively MCP JSONL in server mode.
  server.server.onerror = () => { process.stderr.write('MCP protocol error.\n'); };
  let closing = false;
  const close = (): void => {
    if (closing) return;
    closing = true;
    void server.close().catch(() => { process.exitCode = 1; });
  };
  process.once('SIGINT', close);
  process.once('SIGTERM', close);
  process.stdin.once('end', close);
  await server.connect(transport);
}

main().catch((error: unknown) => {
  if (error instanceof BridgeError) process.stderr.write(`${error.code}: ${error.message}\n`);
  else process.stderr.write('The Dawn of War IV MCP server could not start.\n');
  process.exitCode = 1;
});
