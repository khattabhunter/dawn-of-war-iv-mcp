# Dawn of War IV MCP Bridge

An original, open-source integration that connects an MCP-compatible AI client to **Warhammer 40,000: Dawn of War IV** through a local game plugin. Commands use the game's own interfaces; no mouse automation is required.

[Source and issues](https://github.com/khattabhunter/dawn-of-war-iv-mcp)

**Development preview: 0.1.0-alpha.1.** The server, plugin compilation, and automated Windows pipe/adapter tests are available. Loading the plugin in the actual game and executing gameplay commands have **not yet been verified**. Do not interpret the automated fixtures as a working-game demonstration. See [validation status](docs/VALIDATION.md).

## What is implemented

| Tool | Current adapter scope |
| --- | --- |
| `dow4_status` | Plugin version, binding diagnostics, build fingerprint, main-thread heartbeat. |
| `dow4_get_capabilities` | Discover methods and order kinds exposed by the running plugin. |
| `dow4_get_state` | Local offline battle tick, resources, player slot, pause state and battle generation. |
| `dow4_list_entities` | Up to 200 owned or currently visible entities, including IDs and native map positions. |
| `dow4_get_events` | Recent commands issued through this bridge; not a complete combat-event feed. |
| `dow4_issue_order` | Move, attack-move, attack and stop using owned selectable entities. |
| `dow4_set_paused` | Pause an unpaused match and resume only a pause this bridge owns. |

Every gameplay capability above still needs live validation. Control is gated to the inspected build fingerprint; unrecognized builds cannot issue orders or pause. Multiplayer, replays, editor sessions and finished battles are rejected. Only one MCP client process should connect at a time.

This release does not implement production, construction, research, retreat, abilities, simulation stepping, campaign/menu control, or autonomous strategy. It does not include an LLM. The protocol server understands some future operations but hides them unless the game adapter advertises them.

## Requirements

- Windows x64 and the game. The inspected build is **6938.118397.2026-11-27T16-58-05 / 2026_11_delivery_release**, Unity 6000.3.23f1, IL2CPP.
- [Dawn of War IV BepInEx Pack](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2) **version 2 / BE.793**, installed separately. It contains game-specific runtime fixes; the generic loader alone is not the documented setup.
- Node.js **20.19 or newer** and an MCP client supporting local stdio servers.

The control gate currently recognizes `GameAssembly.dll` SHA-256:

```text
0106d97fe3c7739f14e26bcb5d4703ad03fabd4f81a66c43904f6bf9b6c25ce8
```

Matching this fingerprint establishes the inspected binary, not that live testing has passed.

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

Both processes must use the same Windows account. The bridge has no TCP listener and no arbitrary memory, code-execution or shell tool. Session credentials stay in `%LOCALAPPDATA%\DoW4Mcp\bridge.json`; do not publish that file. Your chosen AI client controls whether observations go to a local or hosted model.

See [installation/removal](docs/INSTALLATION.md), [live test procedure](docs/SMOKE-TEST.md), [architecture](docs/ARCHITECTURE.md), and [security](docs/SECURITY.md).

## Using commands correctly

Read fresh state and entity IDs before issuing orders. Include `expectedBattleGeneration` to reject commands from a previous match. Movement uses the native `position: {x, y}` reported by entities; `worldPosition` uses a different coordinate convention and must not be substituted. Orders change the current in-game selection to the requested units.

An order acknowledgement means the native command was queued, not that units reached their destination or won a fight. Inspect subsequent entity positions and state. The server does not automatically retry commands after a timeout. A timeout can occur after a command has already taken effect.

Pause/resume uses the game's pause manager. If another pause reason appears, the bridge refuses to resume it. Removing the plugin while it owns a pause does not silently resume the game; use the game's own pause control.

## Build from source

Use a recent .NET SDK capable of building `net6.0` (development used .NET 10), Node.js, and npm. No game DLLs or generated interop are needed to compile this plugin. NuGet resolves the pinned BepInEx build from the configured official feed.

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
