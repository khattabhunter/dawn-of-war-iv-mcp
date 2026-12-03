# Validation status — 0.1.0-alpha.1

This is a development preview, prepared on 3 December 2026. There is no completed live-game validation yet.

| Check | Evidence / status |
| --- | --- |
| Native interface research | Inspected installed build 6938 metadata and relevant native call sites. This is static evidence only. |
| C# plugin compilation | Builds against the exact BepInEx 6.0.0-be.793 NuGet package targeting .NET 6. |
| MCP server | Type checking, MCP SDK stdio round trips, bounded parsing, cancellation and capability tests. |
| Packaged server | Standalone bundle tested outside `node_modules`, including Windows named-pipe communication. |
| Game adapter logic | Fixture assemblies exercise offline gates, ownership, visibility, coordinate validation, pause ownership and unsupported-build control rejection. |
| C# / Node transport | Real Windows named-pipe server and client tests; no game process involved. |
| Loader installation | Required game-specific BepInEx Pack is not bundled. |
| Actual game startup | Pending. |
| Live resources/entities match the screen | Pending. |
| Live move/attack/stop and pause/resume | Pending. |

Automated test output can be reproduced using the commands in the README. Release artifacts include a build report with results for the packaged source. The repository does not contain private game logs, metadata or generated interop.

The exact game fingerprint gates control to the inspected build. Runtime method binding and a healthy update heartbeat are further requirements. Neither replaces the pending [live smoke test](SMOKE-TEST.md).
