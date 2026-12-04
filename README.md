# Dawn of War IV MCP Bridge

An original, open-source integration that connects an MCP-compatible AI client to **Warhammer 40,000: Dawn of War IV** through a local game plugin. Commands use the game's own interfaces; no mouse automation is required.

[Source and issues](https://github.com/khattabhunter/dawn-of-war-iv-mcp) · [Nexus Mods page](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/29)

![Original bridge architecture: MCP client, local bridge and offline game connection. The table below describes the expanded capabilities.](docs/media/overview.png)

**Experimental alpha: 0.2.0-alpha.1.** A model-independent bridge for offline game control and research. It exposes bounded native observations and action catalogs through MCP, plus a dependency-free Python trajectory client. Bring your own local or hosted model and learning system. See the [validation results and limits](docs/VALIDATION.md) and [research guide](docs/RESEARCH.md).

## What is implemented

| Tool | Current adapter scope |
| --- | --- |
| `dow4_status` | Plugin version, binding diagnostics, build fingerprint, main-thread heartbeat. |
| `dow4_get_capabilities` | Discover methods and order kinds exposed by the running plugin. |
| `dow4_get_state` | Local offline battle tick, resources, player slot, pause state and battle generation. |
| `dow4_list_entities` | Up to 200 owned or currently visible entities, including IDs and native map positions. |
| `dow4_inspect_entity` | Health/armour, squad state and member health, structures, veterancy, buffs, capture state and resource production when native actors expose them. |
| `dow4_get_map` | Native playable boundary/bounds and visible or owned resource/capture locations. No hidden map entities or pathability grid. |
| `dow4_observe` | State, detailed entities, local statistics and optional map in one main-thread snapshot, with tick, generation, schema and visibility provenance. |
| `dow4_get_actions` | Per-entity production, research, upgrades, construction and abilities, including passive/active status, costs, conditions, cooldowns and charges where available. |
| `dow4_perform_action` | Execute a freshly discovered, single-use action handle after native availability, ownership, session and target checks. |
| `dow4_get_events` | Recent commands issued through this bridge; not a complete combat-event feed. |
| `dow4_issue_order` | Move, attack-move, attack and stop using owned selectable entities. |
| `dow4_set_paused` | Pause an unpaused match and resume only a pause this bridge owns. |

Control is gated to the tested build fingerprint; unrecognized builds cannot issue orders, perform native actions or pause. The adapter rejects multiplayer, replays, editor sessions and finished battles. These rejection paths have fixture coverage; multiplayer was not exercised live. Only one MCP client process should connect at a time.

This release does not implement deterministic simulation stepping/reset, campaign/menu control, a complete combat-event stream, reward functions or autonomous strategy. Ability families and target types are explicitly limited; discovery reports blocked reasons instead of inventing an executable action. A passive ability is observable, not something the AI can activate. Missing optional native fields are null and listed in `unavailableFields` when a read/binding failed. New game builds can expose different subsets: always discover live capabilities.

## AI experiments and local models

Any client implementing local stdio MCP can use the bridge. Models without native MCP support need a host that presents tool schemas to the model and calls the chosen tools; a model file alone cannot connect to the game. Nothing in this project requires a hosted model API.

The [Python research harness](research/README.md) records observations and explicitly supplied actions as JSONL, including native ticks, generation changes, errors and uncertain outcomes. It also offers a client API for your own policy. It does not train a model or pretend that a real-time wait is a deterministic simulation step. Start with read-only recordings and evaluate action effects in later observations; see [research workflow and limits](docs/RESEARCH.md).

## Requirements

- Windows x64 and the game. The inspected build is **6938.118397.2026-11-27T16-58-05 / 2026_11_delivery_release**, Unity 6000.3.23f1, IL2CPP.
- [Dawn of War IV BepInEx Pack](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2) **version 2 / BE.793**, installed separately. It contains game-specific runtime fixes; the generic loader alone is not the documented setup.
- Node.js **20.19 or newer** and an MCP client supporting local stdio servers.

The control gate currently recognizes `GameAssembly.dll` SHA-256:

```text
0106d97fe3c7739f14e26bcb5d4703ad03fabd4f81a66c43904f6bf9b6c25ce8
```

Compatibility is limited to this fingerprint and the scenarios recorded in the validation results. Other builds, maps, factions and unit types need their own testing.

## Install and connect

1. Close the game and install the required BepInEx Pack from its author's page. Launch once to generate interop, then close the game.
2. Extract this project's release archive. Run its `Install.ps1` with `-GameDirectory` pointing to the inner folder containing `DawnOfWar4.exe`, or copy the archive's `BepInEx` and `tools` contents into that folder manually.
3. Add the MCP server to your client, replacing this example with your installation path:

```json
{
  "mcpServers": {
    "dawn-of-war-iv": {
      "command": "node",
      "args": ["C:/Games/DawnOfWar4/tools/dow4-mcp/dow4-mcp.cjs"]
    }
  }
}
```

The installer generates client configuration examples; it does not modify client settings. Start the game and an offline match, reconnect the client, then call `dow4_status` and `dow4_get_capabilities`. The server initially exposes diagnostics only and updates its tools after capabilities are discovered. Some clients need a tool refresh.

Run the server's diagnostic command without an MCP client:

```powershell
node 'C:\Games\DawnOfWar4\tools\dow4-mcp\dow4-mcp.cjs' --check
```

Run the game and MCP client under the same Windows account, preferably without administrator privileges. An elevated game can cause pipe `EPERM` or `ACCESS_DENIED` failures from a normal client; close and relaunch the game normally before reconnecting. If elevation is necessary, both processes may need matching elevation. The installer and bridge do not elevate either process automatically.

The bridge has no TCP listener and no arbitrary memory, code-execution or shell tool. Session credentials stay in `%LOCALAPPDATA%\DoW4Mcp\bridge.json`; do not publish that file. Your chosen AI client controls whether observations go to a local or hosted model.

See [installation/removal](docs/INSTALLATION.md), [live test procedure](docs/SMOKE-TEST.md), [architecture](docs/ARCHITECTURE.md), and [security](docs/SECURITY.md).

## Using commands correctly

Read fresh state and entity IDs before issuing orders. Include `expectedBattleGeneration` to reject commands from a previous match. Movement uses the native `position: {x, y}` reported by entities; `worldPosition` uses a different coordinate convention and must not be substituted. Orders change the current in-game selection to the requested units.

For economy or ability commands, call `dow4_get_actions` for an owned entity and select an action with `available: true`. Pass its `actionId` and the required `expectedBattleGeneration` to `dow4_perform_action`; use only the target inputs described by that action. Handles expire after 30 seconds and are consumed before dispatch/selection side effects. Execution re-reads native conditions and costs. Placement, pathing and detailed ability targeting still belong to the game's simulation, so `queued` is not proof of successful completion. Construction and abilities use the same deferred selection confirmation as orders.

**Resume the match before issuing orders.** The game's native handler discards ordinary orders while paused. A call that starts while paused returns `GAME_PAUSED` before changing selection. If a pause begins while selection is already pending, selection may already have changed, but gameplay dispatch is rejected. Read state while paused, resume a bridge-owned pause, then send the order. A pause created by the player must be resumed in the game.

An order acknowledgement means the native command was queued, not that units reached their destination or won a fight. Inspect subsequent entity positions and state. The server does not automatically retry commands after a timeout. A timeout can occur after a command has already taken effect.

Orders use two phases: request selection, then wait for a later simulation tick and the exact requested selected units before native dispatch. Selection confirmation times out after three seconds. Cancellation or timeout can leave selection changed even when the gameplay order was not sent. While confirmation is pending, following state/pause requests wait behind it. The first move from an empty selection was verified live after this fix.

Pause/resume uses the game's pause manager. If another pause reason appears, the bridge refuses to resume it. Removing the plugin while it owns a pause does not silently resume the game; use the game's own pause control.

## Build from source

Use .NET SDK 10 for the fixture suite and release script, Node.js, and npm. The release build also requires Python 3.10+ for the research client tests; Python is optional for normal MCP use. The plugin targets `net6.0`; no game DLLs or generated interop are needed to compile it. NuGet resolves the pinned BepInEx build from the configured official feed. Users of the packaged release need Node.js, not the .NET SDK or npm.

```powershell
dotnet restore plugin/DawnOfWarIV.McpBridge.csproj --locked-mode
dotnet build plugin/DawnOfWarIV.McpBridge.csproj -c Release --no-restore
cd server
npm ci --ignore-scripts
npm run check
npm run bundle
npm run test:bundle
cd ..
dotnet run --project plugin-tests/PluginTests.csproj -c Release
```

`plugin-tests` uses explicitly named fixture assemblies, not game binaries. Its Windows tests exercise the real C# pipe server and Node bridge client together. The fixtures are never included in the plugin archive. The release build script is `scripts/Build-Release.ps1`.

## License and attribution

Original project source is [MIT licensed](LICENSE). The bundled server includes dependency license notices. BepInEx, the game-specific BepInEx Pack, game binaries, metadata, generated game interop, saves and Cheat Engine tables are not redistributed.

OpenAI Codex generated the majority of the initial source and documentation, with automated validation and explicit separation of fixture tests from live-game evidence. This is unofficial community tooling with no affiliation to the game's creators or publishers.
