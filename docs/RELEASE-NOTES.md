# Dawn of War IV MCP 0.2.0-alpha.1

Expands the experimental offline bridge with native observations, action discovery and a Python research recorder. Connect a local or hosted model through an MCP-compatible client; the project supplies the game interface, not a trained player.

- **Richer observations:** inspect owned/currently visible entities and native map information, or combine state, bounded entity details and optional map data in one main-thread observation. Preserve tick, generation, visibility provenance, truncation and unavailable fields.
- **Native action catalogs:** discover per-entity production, research, upgrades, construction and abilities, including available costs, conditions, active/passive status, cooldowns, charges and target requirements.
- **Guarded execution:** request an available option through its fresh, single-use 30-second handle. Recheck match/player identity, ownership, targeting, native readiness and affordability. Selection-dependent actions wait for a later tick and exact selection; passive/invisible abilities are not executable.
- **Research harness:** dependency-free Python 3.10+ stdio client and finite JSONL recorder. Read-only samples or explicit supplied scripts, generation guards, request/result timing, bounded duration/steps/output, cancellation and no automatic retries.
- **Live observations:** one offline session showed a newly produced unit, two completed structures, an installed upgrade, completed research, and a Retreat ability changing the unit's order/state and returning it toward base. Five-cycle read-only recordings succeeded both paused and unpaused; the unpaused recording retained 16 complete call/result pairs with ticks progressing from 2766 to 2801.
- **Local automated checks:** **47 server tests, 95 plugin/transport fixtures and 32 research tests passed**. Research tests include the production Node MCP server/official SDK transport with a fake bridge. These are fixture results, not a claim that this source already passed hosted CI. The final queued-research rejection guard has fixture coverage; that rejection was not tested live.

Native action paths remain **experimental**. The live results above use later native observations as evidence; an acknowledgement alone establishes only command submission. See [live evidence and limits](https://github.com/khattabhunter/dawn-of-war-iv-mcp/blob/main/docs/VALIDATION.md) for exact scenarios. Other abilities/targets, construction locations, maps/factions, ability damage, complete matches, continuous sampling coverage and model playing strength are not established.

Requires Windows x64, supported game build **6938.118397.2026-11-27T16-58-05**, the separate [BepInEx Pack version 2 / BE.793](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2), Node.js **20.19+**, and an MCP stdio client. Python **3.10+** is optional for recording and required for source release checks. The package includes the plugin, standalone server, installer, research source/examples, documentation and dependency notices; no game/loader binaries, trajectories, model weights or test fixtures.

Protocol remains **1**; update plugin and server together. Use one client process under the game's Windows account, preferably with normal privileges. The SHA-256 sidecar verifies the exact ZIP.

**Not a full-game bot or deterministic RL environment:** no reset/seed control, deterministic simulation stepping, reward function, complete combat-event feed, campaign/menu automation, multiplayer play or trained autonomous strategy. Timeout/cancellation can leave an action's outcome uncertain or selection changed. Inspect state before issuing a new command.

[Source and issues](https://github.com/khattabhunter/dawn-of-war-iv-mcp) · [Research guide](https://github.com/khattabhunter/dawn-of-war-iv-mcp/blob/main/docs/RESEARCH.md)

Original source is MIT licensed. OpenAI Codex generated the majority of the source and documentation; dependencies retain their own licenses. This unofficial tool is not affiliated with the game's creators or publishers.
