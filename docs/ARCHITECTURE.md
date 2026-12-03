# Architecture

Dawn of War IV MCP connects an MCP client to a plugin running inside the game. The client can use either a local model or a hosted model. The model is supplied by the client; this project does not ship model weights.

```mermaid
flowchart LR
    A[MCP client and model] <-->|MCP over stdio| B[Node.js MCP server]
    B <-->|Authenticated local named pipe| C[BepInEx plugin]
    C <-->|Main-thread state reads and supported orders| D[Dawn of War IV]
```

## Responsibilities

The MCP server validates tool arguments and communicates over a local named pipe. It does not read arbitrary process memory, inject code, execute shell commands for a model, or infer that an order succeeded from a successful pipe write.

The plugin supplies the game-specific adapter. It discovers the supported game interfaces, reads state, and schedules supported operations on the game thread. A tool is usable only when its capability is available in the current game session. Unsupported versions, absent matches, unavailable bindings, and invalid requests must produce explicit errors.

The MCP client chooses when to invoke tools. A connected server alone does not create an autonomous player, provide strategic skill, or keep a chat-based assistant running indefinitely. A separate orchestration loop can use these tools for longer sessions.

## Local bridge protocol

The plugin advertises its current endpoint in:

```text
%LOCALAPPDATA%\DoW4Mcp\bridge.json
```

The discovery document contains a protocol version, process ID, pipe name, session token, and start timestamp. Treat this file as private local session data. It is not a user-editable MCP configuration or a file to include in a bug report.

The server can use a different discovery-file path through `DOW4_MCP_BRIDGE_FILE`. That override changes where the server reads the endpoint; it must not enable a remote TCP endpoint.

Protocol version 1 uses one JSON request and one JSON response, each terminated by a newline, on a connection opened for that call:

```json
{"version":1,"id":"request-id","token":"session-token","method":"bridge.status","params":{}}
```

```json
{"version":1,"id":"request-id","ok":true,"result":{}}
```

```json
{"version":1,"id":"request-id","ok":false,"error":{"code":"UNSUPPORTED","message":"This operation is not available in the current session."}}
```

The request ID must match the response ID. Requests and responses are bounded, timeouts are finite, and disconnected or malformed peers must not leave the server waiting indefinitely. The named pipe is restricted to the current Windows user and requests require the current session token.

The client keeps both pipe directions open while awaiting its response, then closes immediately after receiving the complete response line. The plugin waits for that close before recycling the connection, preventing Windows from discarding an unread response tail.

## Tool contract

This is the public contract. The presence of a tool name is not proof that its game capability is supported by a particular build. Call `dow4_get_capabilities` first.

The table includes protocol capabilities reserved for later adapters. Version 0.1.0-alpha.1 does not expose retreat or simulation stepping; its events are only a journal of bridge-issued commands. All current gameplay bindings await live validation.

| MCP tool | Bridge method | Purpose |
| --- | --- | --- |
| `dow4_status` | `bridge.status` | Read plugin and connection status. |
| `dow4_get_capabilities` | `bridge.capabilities` | Inspect supported and unavailable operations. |
| `dow4_get_state` | `game.state` | Read the adapter's current match snapshot. |
| `dow4_list_entities` | `game.entities` | Read a bounded list of local or player-visible entities. |
| `dow4_get_events` | `game.events` | Read a bounded sequence of recent events. |
| `dow4_issue_order` | `game.order` | Issue a supported move, attack-move, attack, stop, or retreat order. |
| `dow4_set_paused` | `game.pause` | Set pause state when supported. |
| `dow4_step` | `game.step` | Advance a bounded simulation interval when supported. |

Orders identify entities with adapter-provided IDs. Clients must refresh state when entities disappear, ownership changes, the match changes, or the plugin session restarts. IDs must never be interpreted as arbitrary native addresses.

## Game version changes

Game updates can change types, methods, layouts, and simulation behavior. Capability detection must prevent an unavailable binding from being treated as a working feature. Compatibility claims in release notes refer to the build and scenarios actually tested.

Game assemblies, metadata, and generated interop assemblies stay on the user's machine. They are not included in the source repository or release package. The required BepInEx loader is installed separately from its own distribution.
