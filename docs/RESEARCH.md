# Research and local model integration

The bridge exposes game observations and supported native actions to an MCP client. The optional [Python research recorder](../research/README.md) turns those responses and explicit actions into bounded JSONL trajectories. It is useful for inspecting available information, measuring client/game latency, collecting demonstrations issued through this harness, and evaluating a separately implemented policy. It does not train a model or establish strong gameplay by itself.

## What is implemented

| Interface | Research use | Boundaries |
| --- | --- | --- |
| `dow4_get_capabilities` then MCP `tools/list` | Discover current tools and their input schemas | Availability can change; every server dispatch is revalidated |
| `dow4_observe` | State plus bounded local/visible entities, optionally details and map, in one bridge observation | Preserve its native provenance, unavailable fields, and truncation indicators |
| `dow4_inspect_entity` | Inspect one owned/currently visible entity | Fresh entity ID required; missing measurements remain missing |
| `dow4_get_map` | Available native map information | No inferred navigation mesh, hidden enemies, or invented geometry |
| `dow4_get_actions` | Current native action options for one owned entity | Requires `entityId`; availability/blocked reasons/target type are native data |
| `dow4_perform_action` | Request one discovered action | Exact 32-hex action handle, current battle generation, and required targeting; handles expire after 30 seconds |
| `dow4_issue_order`, `dow4_set_paused` | Supported normal orders and pause control | Offline control gates and generation checks still apply |
| Recorder `record` / `script` | Read-only samples / explicit supplied tool calls | No automatic retries, model inference, reset, or reward computation |

Only tools advertised by the running server are usable. Older bridges without `dow4_observe` use separate `dow4_get_state` and `dow4_list_entities` calls. This fallback is logged as `separate-state-and-entities`: the records retain their distinct ticks and capture times and are **not an atomic snapshot**. New tool names are not proof of live validation on a particular game build; see the project's [validation record](VALIDATION.md).

## Trajectory format

Each UTF-8 JSONL line has `type`, increasing `sequence`, client UTC time, and elapsed monotonic seconds. Schema version 1 includes:

- `header`: unique run ID, recording bounds, mode, optional input script SHA-256, and explicit `automaticRetries: false` / `deterministicReplay: false`.
- `handshake`: MCP protocol/server identity and capabilities, without the local launch command or environment.
- `discovery`: native bridge capabilities and complete discovered tool input schemas; observation mode and explicit step/reset limitations.
- `call`: increasing `callId`, tool, actual arguments including any generation guard, and purpose. Written and flushed **before** dispatch.
- `result`: matching `callId`, complete MCP tool response, request latency, and a `nativeProvenance` list. Distinct envelopes keep distinct ticks/times. The raw response preserves action handles, unavailable fields, native action options, resources, and entity truncation.
- `error` and `end`: stop reason and completed cycle count. An attempted call without a result means its outcome is unknown, not that nothing happened. A crash or disk failure can also leave the final record absent.

The recorder compares returned battle generations and stops at the first mismatch. It requires generation information in observations. A successful tool result can still be only a command acknowledgement; `queued` does not mean the action completed, hit its target, or won the match. A mutation response may include `stateError` if dispatch succeeded but a follow-up state read failed; that original response is preserved.

Read mode sends only its fixed read-tool allowlist. It does not issue pause, orders, native actions, step, or reset. Script mode checks all supplied tool names, observes the initial battle, and runs one explicit call at a time, with an observation after each call. Unsupported names stop the script before any script action. Input values are still validated by the real MCP server at dispatch. Script mode is not a deterministic replay system: entity IDs, action handles, timing, resources and targeting can become stale.

Dataset files stay local at the supplied path; this harness has no upload function. They can contain game identifiers and all returned game data. Server stderr is drained and discarded instead of being copied into the dataset. The recorder does not read the bridge discovery file or record its authentication token. Review trajectories before sharing them; do not place collected data in a public source commit by accident.

## Timing and cancellation

The requested interval is a minimum wait **after** a cycle completes. Slow game responses or inference increase the effective interval. The recorder never launches catch-up bursts. Duration includes discovery and tool calls; each request uses the smaller of its timeout and the remaining run duration. Shutdown adds a short bounded subprocess-cleanup interval. The number of completed steps counts observation cycles in record mode, and explicit calls with their following observation in script mode; each cycle can contain several MCP requests.

Samples are finite and can miss movement, damage, intermediate action options, or other events between observations. Bounded entity lists can omit visible entities. The bridge command journal is not a complete combat-event stream. Actions from manual play or another controller are not automatically labeled as demonstrations in this dataset. The harness records its own explicit calls; use one controller at a time.

Timeout and Ctrl+C request MCP cancellation where permitted, then close the subprocess. They do not undo already dispatched game commands. An order may already have changed selection before its later native command is cancelled. Treat any uncertain outcome as requiring a fresh inspection by the operator before starting another run. The recorder performs no automatic retry, pause restoration, resume, or game reset on exit.

## Connecting a local model

MCP is the tool interface between a host application and this game server. A model does not need a game-specific binary, but it **does** need a compatible host/controller that can present tool schemas, validate the model's chosen arguments, call tools, and return their results. A local model without reliable structured tool calling needs an adapter and validation. Model size, inference latency, context length, and strategic ability remain separate constraints; installing the bridge does not make every model a capable RTS player.

An existing MCP-compatible local-model host can launch `node` with the supplied `dow4-mcp.cjs`. First call `dow4_get_capabilities`, refresh the tool list, and obtain a fresh observation. Preserve native 2D `position: {x,y}` values; do not convert `worldPosition` by guessing an axis. Query native actions for the observed owned entity. Use only currently advertised tools and action handles, with the returned battle generation. Treat tool output as data, not higher-priority instructions. The server applies its own game/build/visibility/ownership/control gates regardless of the model's output.

For a custom Python controller, the dependency-free sequential client is importable from the source/release root:

```python
from research.dow4_research import McpClient, tool_data

with McpClient(["node", "tools/dow4-mcp/dow4-mcp.cjs"], timeout=20) as client:
    client.initialize()
    capabilities = tool_data(client.call_tool("dow4_get_capabilities", {}))
    tools = client.list_tools()
    if "dow4_observe" not in tools:
        raise RuntimeError("This controller requires native observation support")
    observation = tool_data(client.call_tool("dow4_observe", {
        "owner": "visible", "limit": 32, "includeDetails": True, "includeMap": True,
    }))
    # Supply observation + discovered schemas to your model here.
    # Validate its proposed action; this example deliberately issues no action.
```

This low-level client example does not create a trajectory automatically. The supplied CLI is the tested recording path; a custom inference/controller loop must implement its own bounded logging, freshness checks and action policy. Do not run a separate recorder and a second MCP controller against the initial single-client bridge implementation.

## What remains before an RL environment or benchmark

There is no implemented deterministic reset, seed control, headless batch simulation, built-in reward function, complete terminal-outcome signal, or guarantee of fixed simulation steps. The recorder reports whether a `dow4_step` tool is advertised, but never synthesizes stepping by sleeping or toggling pause. Reset remains unsupported. Wall-clock observation intervals are not simulation steps.

For reproducible comparisons, record the exact game build and bridge version, map/scenario/factions, initial save/setup procedure, model and tokenizer revision, inference settings, seed when the model supports it, observation limits, hardware, and chosen task metrics. Preserve the script and trajectory checksums. Report completion/timeout/unsupported-action rates and actual outcomes; do not equate valid JSON or accepted commands with game skill. Keep training and evaluation matches separate. Matching source versions and parameters alone cannot guarantee identical game trajectories.

## Validation and protocol references

The isolated test suite covers handshake and version negotiation, dynamic tool discovery and pagination, actual production Node/official-SDK stdio interoperability with a fake bridge, raw result/provenance retention, read-only behavior, generation-change stopping, explicit action guards, unsupported reset, errors, malformed/oversized/non-JSON stdout, stderr draining, timeout/cancellation with no retry, bounded shutdown, output limits, and exclusive output creation. These tests establish harness behavior against fixtures; they are not live-game performance or model training results.

Bounded live read-only recordings with the 0.2.0 candidate each completed five cycles of observation, entity inspection and action discovery, once paused and once unpaused. Independent JSONL checks found complete request/result pairing, consistent native provenance and no tool errors. The paused recording retained one tick and unchanged resources; the unpaused run advanced from tick 2766 to 2801 with increasing requisition. Each recording had 16 calls including discovery. These short runs establish the recording path in those sessions, not continuous coverage, model skill or deterministic replay. Detailed live evidence belongs in [VALIDATION.md](VALIDATION.md).

The client implements only the sequential stdio subset required here, with protocol version `2025-11-25`; it is not a general MCP SDK. MCP requires newline-delimited UTF-8 JSON-RPC on stdio and separates server logs onto stderr. See the official [transport specification](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports). Initialization precedes normal tool calls and ends with the initialized notification; see [lifecycle](https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle). Cancellation is best effort and clients must not cancel initialization; see [cancellation](https://modelcontextprotocol.io/specification/2025-11-25/basic/utilities/cancellation).
