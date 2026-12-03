# Dawn of War IV MCP Bridge

Connect an MCP-compatible assistant to Dawn of War IV through native game-state and control tools. Experimental **0.1.0-alpha.1**, tested in a live offline match against AI.

## What this does

A BepInEx plugin runs inside the game and communicates with a local Node.js MCP server. Your MCP client can read the match and issue supported native orders without controlling the mouse.

The release provides status/capability discovery, battle resources and ticks, owned or visible entities, move, attack-move, attack, stop and bridge-owned pause/resume. It also exposes a small journal of commands issued through the bridge.

Live testing confirmed state/entity/resource reads, movement, stopping and pause/resume through an MCP SDK client. Attack-move movement and attack pursuit were observed. Damage, kills, complete matches, other factions/maps and long unattended play have not been verified.

Bring your own MCP client and local or hosted model. This mod does not include a model, trained strategy or complete autonomous player. Production, construction, research, abilities, retreat, simulation stepping and campaign/menu automation are not implemented. Use offline single-player matches; multiplayer is unsupported.

## Compatibility and requirements

- Version **0.1.0-alpha.1**, protocol **1**.
- Tested build **6938.118397.2026-11-27T16-58-05 / 2026_11_delivery_release**, Windows x64, Unity **6000.3.23f1**, IL2CPP.
- [Dawn of War IV BepInEx Pack](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2), **version 2 / BE.793**, installed separately.
- Node.js **20.19 or newer** and a local MCP stdio client. Packaged users do not need npm or the .NET SDK.
- [Source, documentation and issues](https://github.com/khattabhunter/dawn-of-war-iv-mcp).
- [Live results and untested cases](https://github.com/khattabhunter/dawn-of-war-iv-mcp/blob/main/docs/VALIDATION.md).

Control is enabled only for the supported binary fingerprint recorded in the README. The capabilities tool reports available tools. Use one MCP client process at a time.

## Install and connect

1. Close the game. Install the required BepInEx Pack from its author's page. Launch once to generate interop files, then close.
2. Extract this archive. Run `Install.ps1` with `-GameDirectory` pointing to the inner folder containing `DawnOfWar4.exe`, or copy the archive's `BepInEx` and `tools` folders into that folder.
3. The plugin belongs at `BepInEx\plugins\DawnOfWarIV.McpBridge\DawnOfWarIV.McpBridge.dll`; the standalone server at `tools\dow4-mcp\dow4-mcp.cjs`.
4. Configure your client to launch `node` with the absolute path to `dow4-mcp.cjs`. The installer generates JSON/TOML examples without editing client settings.
5. Launch the game normally, preferably without administrator privileges, and enter an offline match. Connect, call `dow4_status` and `dow4_get_capabilities`, then refresh your client's tools if needed.

Use the same Windows account for game and client. For `EPERM` or `ACCESS_DENIED`, check elevation: relaunch the game normally before reconnecting, or match privileges if elevation is necessary. Neither installer nor bridge elevates processes automatically.

## Using orders

Read fresh state and entity IDs. Use selectable entities owned by the local player and include the current battle generation to reject stale commands. Movement uses native `position` with **x and y**, not three-dimensional `worldPosition`. Orders change the in-game selection.

**Resume before issuing orders.** The game discards ordinary commands while paused; the bridge returns `GAME_PAUSED` before changing selection. Read while paused, resume a bridge-owned pause, then send the order. Resume player-created pauses in the game.

Acknowledgement means the native command was queued. Check later positions/state for the effect. Commands are not automatically retried after timeouts because an earlier command may already have taken effect. The journal records bridge activity, not combat completion.

The bridge waits for selection to apply on a later simulation tick before sending an order; the first move from an empty selection was verified live after this fix. Selection confirmation has a three-second limit. Cancellation or timeout can leave selection changed even when no gameplay order was sent. Following reads/pause requests wait behind a pending order until it resolves or is cancelled.

## Local connection and privacy

The bridge uses an authenticated Windows named pipe restricted to the current user. It has no TCP listener, arbitrary memory tool or shell-execution tool. Your MCP client decides whether observations go to a local or hosted model.

No token needs to be copied into client configuration. Do not share `%LOCALAPPDATA%\DoW4Mcp\bridge.json`; it contains the session token. Remove tokens and personal paths from bug reports.

## Remove or roll back

Close the game and stop the MCP server. Remove `BepInEx\plugins\DawnOfWarIV.McpBridge`, remove the server entry from your MCP client, and remove `tools\dow4-mcp` if no longer needed. Keep backups if restoring an earlier version. Other BepInEx mods can remain installed.

## AI disclosure

OpenAI Codex generated the majority of the initial source, documentation and this description. Development included source review, automated checks and the specific live tests above. This release contains AI-generated code and AI-written media/text. No error-free operation or playing-skill claim is made.

## Credits and permissions

Original source is [MIT licensed](https://github.com/khattabhunter/dawn-of-war-iv-mcp/blob/main/LICENSE). Server dependencies retain their own licenses and notices.

- [BepInEx](https://github.com/BepInEx/BepInEx) and [Il2CppInterop](https://github.com/BepInEx/Il2CppInterop) provide runtime infrastructure.
- The [Dawn of War IV BepInEx Pack](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2) is a separate required download, not redistributed here.
- [Model Context Protocol](https://modelcontextprotocol.io/) provides the client/server tool protocol.

Unofficial community tooling with no affiliation to the game's creators or publishers. No game binaries, metadata, generated game interop, saves, Cheat Engine tables or other authors' mod packages are included.
