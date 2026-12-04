# Changelog

## 0.2.0-alpha.1: observations, action discovery and research recording

4 December 2026. Expands the offline bridge with native entity inspection, map queries and combined observations. See [VALIDATION.md](VALIDATION.md) for measured coverage and [RESEARCH.md](RESEARCH.md) for dataset and policy integration.

- Added bounded health/armour, squad state, veterancy, buffs, capture/resource-point observations and static map bounds, preserving the local player's visibility filter.
- Added a combined main-thread snapshot with native tick, generation, schema/provenance metadata, local cumulative statistics, explicit missing values and collection limits.
- Added per-entity catalogs for production, research, construction, upgrades and abilities. Active/passive modes, costs, readiness, cooldowns, charges and blocked reasons come from native actors where supported.
- Blocked duplicate research starts when native queue position indicates existing work, even when the native availability flag remains true for cancellation.
- Removed release DLL debug records containing absolute local build paths.
- Added short-lived, single-use action handles. Execution checks current native availability, session, ownership and target relationship; selection-dependent commands wait for a later tick and exact selection.
- Added a dependency-free Python stdio MCP client and bounded JSONL observation/action recorder with generation guards, cancellation, no automatic mutation retries and honest uncertain-outcome records.
- Added fixture coverage for optional observations, fog filtering, action guards and the research client's real MCP interoperability. Release archives include the research client and examples; no training data or game files are redistributed.

Protocol remains version **1**; update server and plugin together. Deterministic stepping/reset, campaign/menu automation, a complete combat-event stream, reward design and autonomous playing/training algorithms remain outside this release.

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
