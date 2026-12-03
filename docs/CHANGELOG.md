# Changelog

## 0.1.0-alpha.1 — development preview

Prepared 3 December 2026. This preview has automated validation but no completed live-game smoke test.

- Added a bundled MCP stdio server and original BepInEx IL2CPP plugin using authenticated, current-user Windows named pipes.
- Added battle/resource observations, bounded owned/visible entity queries, and a journal of bridge-issued commands.
- Implemented native move, attack-move, attack, stop and owned pause/resume bindings for the inspected 6938 build. These gameplay effects await live testing.
- Restricted control by game fingerprint, offline battle state, entity ownership/visibility and optional battle-generation checks.
- Added bounded queues, cancellation-before-execution, response-ID conflict protection and bounded replay caching. Large response tests found and fixed a Windows pipe truncation bug.
- Added reproducible builds, dependency notices, installation examples and removal instructions.

Requires the separate Dawn of War IV BepInEx Pack version 2 / BE.793. Source compiles against BepInEx 6.0.0-be.793. See [VALIDATION.md](VALIDATION.md) for fixture tests and pending live checks.

No autonomous match player, production, research, construction, abilities, retreat, stepping, campaign or menu automation is included. Protocol version is 1; update the server and plugin together. To roll back, close the game and restore this project's plugin/server files from an earlier installation backup.
