# Dawn of War IV MCP server

The Node.js half of the local game integration. It exposes the installed game bridge to MCP clients over **stdio**. The server itself opens no TCP/HTTP listener and provides no arbitrary code execution or memory-edit tool.

Requires Node.js **20.19 or later** and the companion bridge running in the game. See the repository's installation instructions for the bridge and its supported build.

Release packages include **`dow4-mcp.cjs`**, a single bundled server script. End users do not need npm or a `node_modules` folder:

```powershell
node C:\Tools\dow4-mcp\dow4-mcp.cjs --check
```

For an MCP client, use that script as the argument to `node`. Keep `THIRD_PARTY_NOTICES.txt` with the script when redistributing it. `bundle-manifest.json` records included dependency versions and SHA-256 hashes.

The following build commands are for source contributors:

```powershell
cd server
npm ci --ignore-scripts
npm run build
node dist/index.js --check
```

`--check` reads actual bridge status and exits. It does not simulate a game, install a plugin, or enable commands. Exit codes are 0 for success, 1 for an unavailable/invalid bridge, and 2 for invalid CLI arguments. `--help` and `--version` are also available.

## MCP client configuration

Use an absolute path to the bundled release entrypoint (source builds can instead use `server/dist/index.js`):

```json
{
  "mcpServers": {
    "dawn-of-war-iv": {
      "command": "node",
      "args": ["C:/Tools/dow4-mcp/dow4-mcp.cjs"]
    }
  }
}
```

Adapt the outer configuration format to your client. The MCP server uses stdout exclusively for protocol messages. Diagnostics go to stderr.

By default, discovery is read from `%LOCALAPPDATA%/DoW4Mcp/bridge.json`. Set `DOW4_MCP_BRIDGE_FILE` only when your local bridge uses another discovery file. Keep that file private: it contains the current session token. Do not upload it, paste it into a prompt, or put it in a repository.

## Capabilities and tools

Initially only `dow4_status` and `dow4_get_capabilities` are exposed. Call `dow4_get_capabilities` after starting the game. Its result updates the MCP tool list based on the bridge's live `methods` capability list. Some clients need to refresh their tools after a list-changed notification.

| MCP tool | Bridge method | Effect |
|---|---|---|
| `dow4_status` | `bridge.status` | Read bridge status |
| `dow4_get_capabilities` | `bridge.capabilities` | Discover implemented, validated functions |
| `dow4_get_state` | `game.state` | Read fresh game state |
| `dow4_list_entities` | `game.entities` | Read local/visible entities, at most 200 |
| `dow4_inspect_entity` | `game.inspect_entity` | Read available native details for one owned or visible entity |
| `dow4_get_map` | `game.map` | Read available native map bounds and locations |
| `dow4_observe` | `game.observe` | Read one combined state/entities/details/map observation, at most 200 entities |
| `dow4_get_actions` | `game.actions` | Discover at most 256 native action options for one owned entity |
| `dow4_perform_action` | `game.perform_action` | Request one freshly discovered native action |
| `dow4_get_events` | `game.events` | Read at most 100 events after a sequence |
| `dow4_issue_order` | `game.order` | Submit a normal game order for at most 64 entities |
| `dow4_set_paused` | `game.pause` | Set the simulation pause state |
| `dow4_step` | `game.step` | Advance a paused simulation for 0.05–10 seconds |

This list describes the server's understood protocol. **It does not claim that every function is implemented in the current game adapter.** A tool remains hidden unless the bridge advertises its method. `supportedOrderKinds`, when present, restricts order kinds further. There is no fallback that pretends an unsupported command succeeded.

Orders accept `kind` (`move`, `attack_move`, `attack`, `stop`, or `retreat`) and `entityIds`. Move and attack-move need a **native 2D map** `position` containing x/y, copied from an entity's `position` or a map snapshot. Do not pass `worldPosition` or guess a world-Z conversion. Attack needs `targetId`. Stop and retreat accept neither. Copy IDs and positions from fresh game observations; do not infer memory addresses. Pass `expectedBattleGeneration` from the state with mutation calls to reject stale orders after mission transitions.

Mutation tools return the **bridge's actual acknowledgement**, plus a fresh state when available. `accepted`/`queued` does not mean that movement or combat has completed. If the follow-up state read fails, `stateError` preserves that distinction. A timeout or cancellation after dispatch can leave the outcome uncertain: inspect game state before deciding whether to retry. The server never automatically retries game orders and serializes mutations from the same MCP process.

### Expanded observations and native actions

These tools are understood by the server and remain hidden until their exact methods are advertised by the installed bridge. Their presence in this source does not establish live validation of a particular game build.

`dow4_observe` accepts `owner` (`local` or `visible`, default `local`), `limit` (1–200, default 32), `includeDetails` (default `true`), and `includeMap` (default `true`). It requests one combined native observation rather than stitching several server-side reads together. `dow4_inspect_entity` requires a numeric, nonnegative signed 32-bit `entityId`. Both tools and `dow4_get_map` accept an optional `expectedBattleGeneration` guard.

Native observations carry their own `schemaVersion`, `source`, `battleGeneration`, `tick`, `capturedAt`, `perspective`, and `visibilityPolicy`. Preserve these fields with recordings. The server passes them through without manufacturing a tick or timestamp. Unknown metrics remain `null` with `unavailableFields`; absence of a value is not zero. Respect truncation indicators and the local-player visibility policy. No tool enables hidden-enemy inspection.

`dow4_get_actions` requires one owned entity's numeric `entityId`, with `limit` (1–256, default 64) and optional `expectedBattleGeneration`. Discover owned entities first, then inspect the entity of interest. The bridge returns current options with availability, blocking reasons, targeting information, and opaque action handles. An advertised option is not necessarily executable; native availability can change after the observation.

`dow4_perform_action` accepts a 32-character hexadecimal `actionId` copied from that discovery and **requires** `expectedBattleGeneration`. The handle binds the observed entity and expires after 30 seconds. Optional `position`, `targetId`, and `direction` must match the discovered option's targeting requirements. Position/direction are strict `{x,y}` objects with finite coordinates within ±100,000; `targetId` is a numeric nonnegative signed 32-bit ID. The plugin rechecks the handle, battle, ownership, target, and native availability before execution. There is no generic native-call, script, or guessed-option escape hatch.

Action handles are gameplay references, not the bridge's authentication token. Research clients should preserve handles when needed for a deliberate subsequent action while excluding discovery credentials. Trajectory recording belongs in a client or harness; this server does not write recordings or accept output file paths through MCP.

This initial release supports **one MCP client process at a time**. Every bridge call from that process is serialized for the plugin's single pipe listener. A second MCP process can receive a bridge-busy/unavailable error. Close the unused client before retrying. The socket stays full-duplex open while waiting for its response, allowing the plugin to detect a cancelled/disconnected caller.

## Local bridge protocol

Discovery format:

```json
{
  "protocolVersion": 1,
  "processId": 1234,
  "pipeName": "\\\\.\\pipe\\dow4-mcp-1234-example",
  "token": "<32–256 character session credential>",
  "startedAt": "2026-12-03T12:00:00Z"
}
```

Only a local Windows pipe named `\\.\pipe\dow4-mcp-…` is accepted. Each request uses a new connection and UUID, and sends one UTF-8 JSON line:

```json
{"version":1,"id":"<UUID>","token":"<session token>","method":"game.state","params":{}}
```

The response is one line, either:

```json
{"version":1,"id":"<same UUID>","ok":true,"result":{}}
```

or:

```json
{"version":1,"id":"<same UUID>","ok":false,"error":{"code":"OFFLINE_ONLY","message":"This command requires an offline match."}}
```

Limits: discovery 8 KiB, requests 64 KiB, responses 4 MiB, response timeout 15 seconds. Invalid JSON, wrong IDs/protocol versions, unexpected protocol properties, credential disclosure, and oversized messages fail closed. Game-side authorization and bounds checks remain the plugin's responsibility; the MCP schema is an additional layer.

## Development validation

```powershell
npm run check
npm run bundle
npm run test:bundle
```

The tests exercise the real MCP SDK handshake/list/call path with explicitly marked test fixtures, capability changes, input constraints, command serialization, bounded pipe parsing, failures/cancellation, token suppression, and the CLI. On Windows an additional test launches a real stdio subprocess against a native named-pipe fixture. These automated fixtures are **not evidence of live game behavior**; live adapter validation is recorded separately.

`npm run bundle` uses the pinned esbuild version to produce `bundle/dow4-mcp.cjs`, an inventory/hash manifest, and complete license notices for packages included in the bundle. It rejects unexpected external runtime packages and missing license files. `npm run test:bundle` copies only the single script outside the repository, then verifies CLI and MCP operation without `node_modules`; on Windows it also performs a named-pipe round-trip.
