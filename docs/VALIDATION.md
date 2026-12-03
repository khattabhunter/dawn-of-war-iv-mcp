# Validation results: 0.1.0-alpha.1

Tested on 3 December 2026 in short offline match sessions against AI on one Windows installation, with a local MCP SDK client talking through the standalone Node server, authenticated named pipe and loaded game plugin. This covers a small set of actions, including a game relaunch for the final guard test; it does not establish autonomous or complete-game play.

Game build: **6938.118397.2026-11-27T16-58-05 / 2026_11_delivery_release**, Unity **6000.3.23f1**, IL2CPP. Loader: the separate **Dawn of War IV BepInEx Pack version 2 / BE.793**. Plugin/server: **0.1.0-alpha.1**, protocol **1**. The README records the supported binary fingerprint.

## Live observations

| Check | Result and evidence | Limit |
| --- | --- | --- |
| Startup and MCP connection | Status reported ready bindings, supported build and a recent game-thread heartbeat. The real SDK client discovered seven methods. | One local setup; no broad client compatibility claim. |
| Main menu | State reported no active match; entities returned `OFFLINE_MATCH_REQUIRED`. | Campaign/menu control is not implemented. |
| Offline state/resources | Returned `LocalPlaying`, generation, player/slot, tick and native resource balances/income. Later active snapshots showed advancing ticks and balances. | Resource semantics across factions and every UI display were not exhaustively compared. |
| Entities | Owned/visible queries returned real IDs, identifiers, ownership, selection flags and native 2D positions. Moving units changed position in later snapshots. | Full fog behavior across maps and factions was not independently audited. |
| Pause | Tick stayed **494** over about **40 seconds**; requisition stayed **543.0101** and power **7.5**. State stayed responsive and reported a bridge-owned pause. | Other live pause causes were not exhaustively exercised. |
| Resume | Bridge-owned pause cleared; subsequent ticks and balances advanced. | Fixtures cover refusing to release player-owned or additional pause causes. |
| Unpaused move | An owned selectable unit moved from about **(338.065, -63.983)** to **(347.349, -139.267)** after the order, about **75.85 native map units**. | One unit/route; not every unit type or pathfinding case. |
| Stop while moving | Stop issued at tick **1987**. At ticks **2025** and **2063**, position remained near **(356.75, -120.41)**, differing by less than **0.007 map units** while simulation continued. | Small formation settling is possible; no exact-zero-velocity guarantee. |
| Attack-move | An unpaused order was acknowledged; position changed from about **(356.747, -120.413)** to **(338.125, -112.520)**. | Automatic engagement, damage and kills were not established. |
| Attack | Order targeted a visible enemy; the unit continued toward it, reaching about **(319.696, -104.656)** in the next observation. | Pursuit observed; hits, damage, kills and victory remain unverified. |
| Event journal | A bounded query returned **16** bridge-issued order/pause records. | Early development records include paused orders later found to be discarded; journal entries do not prove completion. |

These values summarize captured tool results. No session credentials, personal paths, game binaries or raw game logs are included in this report.

## Paused-order regression

Live testing found that ordinary orders issued while paused can be silently discarded even though calling the native command facade succeeds. Two paused movement attempts did not produce the requested movement after resume. The adapter now checks the time manager and returns `GAME_PAUSED` before selection or command dispatch. A missing time manager returns `GAME_NOT_UPDATING`.

Regression fixtures pass for all four order kinds under user-menu and pause-feature causes, with no selection, command, destination or success-event mutation. **The rebuilt guard also passed live after reloading the plugin:** a paused order returned `GAME_PAUSED`; the follow-up state remained at tick **408**, and the journal remained at sequence **1** with only its pause event. Live selection preservation was not independently observed; the fixtures verify that no selection method is called on rejection.

## First-order selection regression

A subsequent fresh-session test found a second native ordering issue: a move acknowledged at tick **414** did not produce movement through tick **646** when no unit had previously been selected. Native selection applies asynchronously; sending selection and movement in one update can capture the old or empty selected set. That failed acknowledgement is not counted as movement proof.

The adapter now selects first, then waits for a later simulation tick and exact selected-ID equality before issuing the gameplay order. The rebuilt plugin passed a fresh-session live test: selection requested at tick **319**, first move dispatched at **321**, and the unit moved from **(338.06488, -63.98288)** to **(348.03036, -138.33041)** by tick **490**, about **75 map units**. This establishes first-order movement with the corrected implementation.

The corrected stop selected at tick **496** and dispatched at **497**. Later positions at ticks **611** and **880** differed by about **0.15 map units**, consistent with small formation settling rather than sustained travel. The stronger initial-session stop observation above is retained separately. A paused stop on the corrected plugin also returned `GAME_PAUSED`.

Deferred dispatch rechecks session/player identity, pause, ownership and target visibility. Selection confirmation expires after three seconds. Cancellation or expiry after the first phase can leave unit selection changed even when no gameplay order is sent. The pending operation holds the queue, so following reads or pause requests wait until it resolves, is cancelled or times out.

## Automated checks

| Check | Result / scope |
| --- | --- |
| MCP server | **40/40**: SDK calls, bounded arguments, capabilities, cancellation, serialization, credential redaction and access-denied diagnostics. |
| Plugin/transport | **54/54**: actual Windows C# pipe server with production Node client, large responses, replay/IDs, disconnect cancellation, queue limits and adapter fixtures, including delayed selection, exact-set/later-tick checks, conflicting orders and cancellation/session/pause changes between phases. |
| Standalone server | Bundle checked outside its source/dependency directory for CLI, MCP and pipe operation. |
| Installer | **7/7** isolated fake-folder checks: planning, install, backups, running-game rejection, tampering, traversal and loader configuration. |
| Plugin compilation | Pinned BepInEx **6.0.0-be.793**, targeting .NET 6. |

The fixture assemblies contain no game code and do not reproduce IL2CPP marshalling. CI and fixtures complement live observations; they do not replace them. Packaged build reports describe automated checks only.

## Not tested live or not supported

- **Not tested live:** other fingerprints, factions/maps/unit types, long sessions, multi-unit combinations, queued-order interactions, complete matches, repeated match transitions, multiplayer rejection, exhaustive fog visibility, damage/kills, interrupted-client behavior during live mutations, and clean uninstall/reinstall with other mods present.
- **Not supported:** construction, production, research, abilities, retreat, simulation stepping, campaign/menu automation, a complete automatic player, training/strategy logic and multiplayer play.
- An LLM and MCP client are supplied separately. No model quality, playing strength, frame-rate impact or hardware performance guarantee has been established.

Use [SMOKE-TEST.md](SMOKE-TEST.md) to extend coverage. Verify orders through later snapshots: acknowledgement means the native command was queued, not completed.
