# Architecture

Dawn of War IV MCP connects an MCP client to a plugin running inside the game. The client can use either a local model or a hosted model. The model is supplied by the client; this project does not ship model weights.

```mermaid
flowchart LR
    A[MCP client and model] <-->|MCP over stdio| B[Node.js MCP server]
    B <-->|Authenticated local named pipe| C[BepInEx plugin]
    C <-->|Main-thread state reads and supported orders| D[Dawn of War IV]
    E[Optional Python research recorder] <-->|MCP over stdio| B
```

## Responsibilities

The MCP server validates tool arguments and communicates over a local named pipe. It does not read arbitrary process memory, inject code, execute shell commands for a model, or infer that an order succeeded from a successful pipe write.

The plugin supplies the game-specific adapter. It discovers supported game interfaces, reads state, and schedules supported operations on the game thread. Game control also requires the recognized game-assembly fingerprint. Unknown builds may expose read-only capabilities when their bindings are available; control remains unavailable. Absent matches, unavailable bindings and invalid requests produce explicit errors.

The MCP client chooses when to invoke tools. A connected server alone does not create an autonomous player, provide strategic skill, or keep a chat-based assistant running indefinitely. A separate orchestration loop can use these tools for longer sessions.

The optional Python recorder is another MCP client, not a second connection to run alongside a controller. It launches the same Node entrypoint, discovers supported tools, and writes finite observations or explicit user-supplied script calls to a local trajectory file. It does not expose a new listener, train a model, or supply an autonomous strategy. See [RESEARCH.md](RESEARCH.md).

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

The table describes the **0.2.0-alpha.1 candidate** contract. Capability availability and live evidence are separate: optional native bindings can be unavailable even when the MCP server implements their schemas. Events remain a journal of bridge-issued commands. Live observations and remaining gaps are recorded in [VALIDATION.md](VALIDATION.md).

| MCP tool | Bridge method | Purpose |
| --- | --- | --- |
| `dow4_status` | `bridge.status` | Read plugin and connection status. |
| `dow4_get_capabilities` | `bridge.capabilities` | Inspect supported and unavailable operations. |
| `dow4_get_state` | `game.state` | Read the adapter's current match snapshot. |
| `dow4_list_entities` | `game.entities` | Read a bounded list of local or player-visible entities. |
| `dow4_inspect_entity` | `game.inspect_entity` | Inspect one owned or currently visible entity with native provenance and explicit unavailable fields. |
| `dow4_get_map` | `game.map` | Read available native map data and bounds without inferring missing geometry. |
| `dow4_observe` | `game.observe` | Read state, bounded visible/local entities, and optional details/map in one main-thread observation. |
| `dow4_get_actions` | `game.actions` | Discover bounded native action options, costs, availability and targeting for one owned entity. |
| `dow4_perform_action` | `game.perform_action` | Request one available native action using its fresh opaque handle and battle generation. |
| `dow4_get_events` | `game.events` | Read a bounded sequence of recent events. |
| `dow4_issue_order` | `game.order` | Issue move, attack-move, attack or stop in an unpaused offline match. |
| `dow4_set_paused` | `game.pause` | Set pause state when supported. |

The standalone `game.order` retreat kind and simulation-stepping method remain unavailable. A native Retreat ability can instead be requested through `game.perform_action` when it is discovered, active and eligible; these are separate interfaces. Environment reset, seed control and a complete combat-event feed are not implemented. Orders and native actions require an observed time manager and reject a paused match before selection or command dispatch. The native game handler otherwise silently discards ordinary orders while paused.

Orders identify entities with adapter-provided IDs. Clients must refresh state when entities disappear, ownership changes, the match changes, or the plugin session restarts. IDs must never be interpreted as arbitrary native addresses.

Orders retain the FIFO queue head across updates: selection is requested first, then native dispatch waits for a later simulation tick and exact selected-ID equality. Session/player identity, pause and entity/target validity are checked again before dispatch. Selection confirmation is limited to three seconds. Cancellation or expiry can leave first-phase selection changes in place; it prevents a later gameplay command. Reads/pause requests queued behind the order wait for resolution or cancellation. A successful acknowledgement and journal entry are produced only after native invocation succeeds.

## Native observation and action contract

New observation envelopes carry schema version, `source: native`, battle generation, simulation tick, capture time and local-player visibility policy. Missing native measurements remain null with `unavailableFields`; list truncation remains visible. Entity queries use only owned/currently visible entities. Native map positions are two-dimensional `{x,y}` and are distinct from Unity world coordinates. A snapshot is bounded, not a complete replay or continuous event stream.

Action readers bind independently for production, research, upgrades, construction and abilities. A discovered option includes native readiness/cost information and a target contract; it can be blocked or unavailable. `game.perform_action` accepts an opaque 32-hex handle, required expected battle generation and only the indicated target inputs. It does not accept arbitrary native option IDs or an arbitrary method name.

Each handle binds an observed entity, option, game/player identity and a 30-second lifetime. It is single-use and consumed before dispatch or selection side effects. The plugin rechecks current ownership, native conditions, costs and targets. Construction and ability actions that depend on selection use deferred selection confirmation. An accepted action still enters the game's normal simulation: native placement/pathing checks and later completion are not established by the acknowledgement. Clients must observe the actual outcome and must not retry a timed-out action automatically.

The Node mutation wrapper preserves a successful native acknowledgement even if its subsequent state read fails, returning `stateError` separately. Research trajectories preserve that distinction, the request/result pairing and each native capture time. Legacy recording uses separate state/entity calls and explicitly labels them as separate observations.

## Game version changes

Game updates can change types, methods, layouts, and simulation behavior. Capability detection must prevent an unavailable binding from being treated as a working feature. Compatibility claims in release notes refer to the build and scenarios actually tested.

Game assemblies, metadata, and generated interop assemblies stay on the user's machine. They are not included in the source repository or release package. The required BepInEx loader is installed separately from its own distribution.
