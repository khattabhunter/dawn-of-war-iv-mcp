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

The table lists the tools exposed by version 0.1.0-alpha.1 on its supported build. Its events are only a journal of bridge-issued commands. Live observations and remaining gaps are recorded in [VALIDATION.md](VALIDATION.md).

| MCP tool | Bridge method | Purpose |
| --- | --- | --- |
| `dow4_status` | `bridge.status` | Read plugin and connection status. |
| `dow4_get_capabilities` | `bridge.capabilities` | Inspect supported and unavailable operations. |
| `dow4_get_state` | `game.state` | Read the adapter's current match snapshot. |
| `dow4_list_entities` | `game.entities` | Read a bounded list of local or player-visible entities. |
| `dow4_get_events` | `game.events` | Read a bounded sequence of recent events. |
| `dow4_issue_order` | `game.order` | Issue move, attack-move, attack or stop in an unpaused offline match. |
| `dow4_set_paused` | `game.pause` | Set pause state when supported. |

Retreat and simulation stepping have protocol definitions reserved for a later adapter; this release does not advertise or execute them. Orders require an observed time manager and reject a paused match before selection or command dispatch. The native game handler otherwise silently discards ordinary orders while paused.

Orders identify entities with adapter-provided IDs. Clients must refresh state when entities disappear, ownership changes, the match changes, or the plugin session restarts. IDs must never be interpreted as arbitrary native addresses.

Orders retain the FIFO queue head across updates: selection is requested first, then native dispatch waits for a later simulation tick and exact selected-ID equality. Session/player identity, pause and entity/target validity are checked again before dispatch. Selection confirmation is limited to three seconds. Cancellation or expiry can leave first-phase selection changes in place; it prevents a later gameplay command. Reads/pause requests queued behind the order wait for resolution or cancellation. A successful acknowledgement and journal entry are produced only after native invocation succeeds.

## Game version changes

Game updates can change types, methods, layouts, and simulation behavior. Capability detection must prevent an unavailable binding from being treated as a working feature. Compatibility claims in release notes refer to the build and scenarios actually tested.

Game assemblies, metadata, and generated interop assemblies stay on the user's machine. They are not included in the source repository or release package. The required BepInEx loader is installed separately from its own distribution.
