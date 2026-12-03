# Dawn of War IV MCP 0.1.0-alpha.1

Experimental Windows integration for offline matches. Connect an MCP client to native game tools through a BepInEx plugin and standalone Node.js server.

- Live-tested native state, resource and entity reads; movement, stopping and bridge-owned pause/resume.
- Orders now wait until the requested selection is confirmed on a later simulation tick. The first move from an initially empty selection was observed moving about 75 map units after this fix.
- Paused orders return `GAME_PAUSED`. Deferred orders recheck session, ownership, visibility, pause and cancellation before native dispatch.
- Attack-move movement and attack pursuit were observed. Damage, kills, complete matches and autonomous strategy remain unverified.
- Automated local validation: **40 server tests, 54 plugin/transport fixtures and 7 installer scenarios**. Hosted release builds rerun these checks; their build report covers automated checks only.

Requires the separate [Dawn of War IV BepInEx Pack version 2 / BE.793](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2), the supported **6938.118397.2026-11-27T16-58-05** game build, Node.js **20.19+**, and an MCP stdio client. The archive includes the original plugin, standalone server, installer, documentation and dependency notices. It contains no game or loader binaries.

Use the same Windows account for game/client and prefer normal privileges. Read the bundled README before installation. The SHA-256 sidecar verifies the ZIP. An acknowledgement means a native order was queued, not that its gameplay goal completed.

**Not a full-game bot:** construction, production, research, abilities, retreat, stepping, campaign/menu automation and multiplayer are unsupported. Bring your own model and orchestration.

[Detailed live evidence and limits](https://github.com/khattabhunter/dawn-of-war-iv-mcp/blob/main/docs/VALIDATION.md) · [Source and issues](https://github.com/khattabhunter/dawn-of-war-iv-mcp)

Original source is MIT licensed. OpenAI Codex generated the majority of the initial source, documentation and overview graphic; dependencies retain their own licenses.
