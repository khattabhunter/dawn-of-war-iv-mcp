# Changelog

## 0.1.0-alpha.1: experimental offline integration

3 December 2026. Initial alpha with live offline observations and automated checks. See [VALIDATION.md](VALIDATION.md) for the exact evidence and gaps.

- Added a standalone MCP stdio server and original BepInEx IL2CPP plugin using authenticated, current-user Windows named pipes.
- Added battle/resource observations, bounded owned/visible entities and a journal of bridge-issued commands. Verified real SDK-to-game reads in an offline match.
- Observed movement, stopping and owned pause/resume. Attack-move movement and attack pursuit were observed; damage, kills and complete-match play remain unverified.
- Added a paused-order guard after live testing found that the native handler silently discards ordinary orders while paused. Orders require an observed time manager and an unpaused match.
- Fixed first-order dispatch capturing an empty/previous selection: wait for a later tick and exact selected-ID equality, then revalidate and send the native order. Fresh-session movement was verified live after this fix.
- Restricted control by game fingerprint, offline state, ownership/visibility and optional battle-generation checks.
- Added bounded queues, cancellation before execution, response-ID conflict protection and bounded replay caching. Large-response testing found and fixed Windows pipe truncation.
- Added access-denied diagnostics for account/elevation mismatches and normal-privilege launch guidance.
- Added pinned builds, dependency notices, a checked installer with backups, client configuration examples and removal instructions.

Requires the separate Dawn of War IV BepInEx Pack **version 2 / BE.793**. Source compiles against BepInEx **6.0.0-be.793**. Automated local checks cover 40 server tests, 54 plugin/transport fixtures and 7 installer scenarios. These are local results, not a claim that the final source has already passed hosted CI.

No autonomous player, production, research, construction, abilities, retreat, stepping, campaign or menu automation is included. Protocol version is **1**; update server and plugin together. To roll back, close the game and restore this project's files from an earlier installation backup.
