# Dawn of War IV MCP - Offline AI Bridge

Connect an MCP-compatible assistant or research controller to Dawn of War IV through native game observations and actions. Experimental **0.2.0-alpha.1** for offline matches. Commands use game interfaces without mouse automation.

## Features

A BepInEx plugin inside the game communicates with a local Node.js MCP server.

- Battle resources, simulation ticks, player/battle identity, pause state and bounded owned/currently visible entities.
- Entity inspection for health/armour, squads, structures, veterancy, buffs and capture/resource information where native actors expose it.
- Native map bounds and available visible/owned locations; combined observations with capture time, generation, visibility provenance and explicit missing/truncated data.
- Per-entity action catalogs for production, research, upgrades, construction and abilities: costs, conditions, cooldowns, charges, active/passive status and blocked reasons.
- Requests for available native actions using short-lived, single-use handles with current match, ownership, targeting and availability checks.
- Move, attack-move, attack, stop and bridge-owned pause/resume; a bounded journal of bridge-issued commands.
- An optional Python client for finite JSONL observation recording and explicitly supplied action scripts.

**Implemented does not mean every action effect is live-verified.** In one offline session, later native observations showed a newly produced unit, two completed structures, an installed upgrade, completed research, and a Retreat ability changing the unit's order and returning it toward base. Finite five-cycle research recordings passed paused and unpaused. Other abilities/targets, maps/factions, placements, damage, full matches and playing strength remain unverified. An accepted request alone is not completion evidence. See the [live validation record](https://github.com/khattabhunter/dawn-of-war-iv-mcp/blob/main/docs/VALIDATION.md). Local automated checks pass **47 server tests, 95 plugin/transport fixtures and 32 research tests**; fixtures are separate from live-game evidence, and the final queued-research rejection guard has not been exercised live.

Bring your own client and local or hosted model. No model weights, training algorithms, reward function, strategic skill or complete autonomous player are included. Deterministic stepping/reset, campaign/menu automation, a pathability grid, a complete combat-event stream and multiplayer are unsupported. Ability families and target types are limited; passive or unavailable options are not executable.

## Requirements

- Version **0.2.0-alpha.1**, bridge protocol **1**. Update plugin and server together.
- Supported build **6938.118397.2026-11-27T16-58-05 / 2026_11_delivery_release**, Windows x64, Unity **6000.3.23f1**, IL2CPP.
- Separate [Dawn of War IV BepInEx Pack version 2 / BE.793](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2).
- Node.js **20.19+** and a client supporting local stdio MCP. Packaged users do not need npm or the .NET SDK.
- Optional Python **3.10+** for the recorder; no Python packages required.

Control requires the supported binary fingerprint recorded in the README. Unknown builds cannot issue orders, pause or native actions; read capabilities depend on available bindings. Use one MCP client process at a time.

## Install and connect

1. Close the game. Install the BepInEx Pack from its author. Launch once to generate interop files, then close.
2. Extract this archive. Run `Install.ps1` with `-GameDirectory` pointing to the inner folder containing `DawnOfWar4.exe`, or copy the archive's `BepInEx` and `tools` folders into it.
3. The plugin belongs at `BepInEx\plugins\DawnOfWarIV.McpBridge\DawnOfWarIV.McpBridge.dll`; the server at `tools\dow4-mcp\dow4-mcp.cjs`.
4. Configure your client to launch `node` with the absolute path to `dow4-mcp.cjs`. The installer supplies configuration examples without editing client settings.
5. Start an offline match, connect, call `dow4_status` and `dow4_get_capabilities`, then refresh the tool list if needed.

Use the same Windows account for game/client, preferably without administrator privileges. For `EPERM` or `ACCESS_DENIED`, relaunch the game normally before reconnecting, or match privileges if elevation is necessary. Neither installer nor bridge elevates automatically.

## Using native commands

Read fresh observations and use their entity IDs and battle generation. Movement uses native two-dimensional `position: {x,y}`, not `worldPosition`. Hidden enemies are not revealed; bounded lists can omit entities or options.

For economy/ability actions, call `dow4_get_actions` for an owned entity. Choose an available option and pass its exact `actionId`, required `expectedBattleGeneration` and indicated target inputs to `dow4_perform_action`. Handles expire after 30 seconds and are consumed before dispatch or selection side effects. Passive/invisible abilities cannot be activated. Native simulation still checks placement, pathing and detailed ability rules.

**Resume before gameplay commands.** Read while paused and resume a bridge-owned pause before dispatch. Resume player-created pauses in the game. An initially paused request is rejected before selection changes. If pause occurs during deferred selection, selection might already have changed, but native dispatch is rejected.

Selection-dependent commands wait for a later simulation tick and exact selected entities, with a three-second confirmation limit. Following reads/pause calls wait behind the pending operation. Cancellation/timeout can leave selection changed, and a command may already have taken effect. No automatic retries are performed. Inspect later observations for effects; the journal records bridge activity, not combat completion.

## Research and local models

From the extracted release root:

```powershell
python -m research.dow4_research record --server .\tools\dow4-mcp\dow4-mcp.cjs --output .\observations.jsonl --duration 30 --max-steps 40
```

This mode only reads. Explicit `script` mode accepts a user-supplied JSONL action file. Output must be new; existing trajectories are never overwritten. Requests/results, provenance, timing and stop reasons are recorded. Generation changes/errors stop the run without retries. Samples have gaps and are not deterministic replay. The harness records its own script calls, not all manual inputs or another controller's actions.

A model file alone cannot connect: use an MCP host/controller that presents schemas, validates proposed arguments and invokes tools. Model latency, hardware needs and playing strength depend on that separate system. See the [research guide](https://github.com/khattabhunter/dawn-of-war-iv-mcp/blob/main/docs/RESEARCH.md). Do not run the recorder and another MCP controller simultaneously.

## Privacy and removal

The authenticated Windows named pipe is restricted to the current user. There is no TCP listener, arbitrary-memory tool or shell-execution tool. Your client decides whether observations go to a local or hosted model.

Do not share `%LOCALAPPDATA%\DoW4Mcp\bridge.json`: it contains the session token. No token needs copying into client settings. Trajectories remain at the supplied local path and can contain game identifiers, action handles and raw observations. Review them before sharing. Action handles are game references, distinct from the private session token.

To remove: close the game/server, remove `BepInEx\plugins\DawnOfWarIV.McpBridge` and the client's MCP entry, then remove `tools\dow4-mcp` if no longer needed. Restore matching plugin/server files to roll back. Keep collected trajectories separately. Other BepInEx mods may remain installed.

## AI disclosure, credits and permissions

OpenAI Codex generated the majority of the source, documentation and this description. Development included source review, automated checks and explicitly recorded live tests. This project contains AI-generated code and AI-written promotional text/media. No error-free operation or playing-strength claim is made.

Original source is [MIT licensed](https://github.com/khattabhunter/dawn-of-war-iv-mcp/blob/main/LICENSE). Dependencies retain their own licenses/notices. [Source and issues](https://github.com/khattabhunter/dawn-of-war-iv-mcp).

- [BepInEx](https://github.com/BepInEx/BepInEx) and [Il2CppInterop](https://github.com/BepInEx/Il2CppInterop): runtime infrastructure.
- [Dawn of War IV BepInEx Pack](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2): separate required download, not redistributed.
- [Model Context Protocol](https://modelcontextprotocol.io/): client/server tool protocol.

Unofficial community tooling, unaffiliated with the game's creators or publishers. No game binaries, metadata, generated game interop, saves, Cheat Engine tables, model weights, collected training data or other authors' mod packages are included.
