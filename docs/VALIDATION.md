# Validation results

## 0.2.0-alpha.1: 4 December 2026

Tested through a real MCP SDK client, the standalone Node server, the authenticated Windows pipe and the loaded plugin in an offline **Cinder's Pit** skirmish: Space Marines against Medium Orks AI. This is a limited integration test, not a completed match or a model-playing benchmark. The game build and loader below are unchanged from 0.1.0.

### New live observations and actions

| Check | Observed evidence | Limit |
| --- | --- | --- |
| Capabilities | Plugin/server reported 0.2.0-alpha.1, twelve methods and all five optional action categories, with no action binding errors. | One supported game fingerprint. |
| Combined observation | One main-thread call returned native state, detailed entities, map and local statistics with matching tick/generation and explicit provenance. The initial corrected snapshot at tick 289, generation 2 contained ten owned entities. | Collection limits are explicit; not a complete world dump. |
| Health and unit details | Headquarters reported 10000/10000 health and armour 10; the initial Infiltrator squad reported 1100/1100, armour 3, five members, combat ranges and veterancy. | Individual model actors did not expose independent damage models; these correctly remain null. |
| Map/resources | Native playable polygon contained four vertices, bounds approximately (-29.502, -455.493) to (457.712, 49.257), plus nine visible capture/resource locations and their native income metadata. | No navigation grid or hidden enemy positions. Exhaustive fog behavior across factions/maps is untested. |
| Production | Infiltrators requested from headquarters 229 at tick 423. Native progress was 0.0167 at tick 429 and 0.6956 at tick 591. At tick 967 a new squad 391 was present and native `EntityProduced` was 1. | One unit type; progress is active work, not a complete production backlog. |
| Construction | Barracks requested at (405, -120), tick 586. New building 378 appeared as `ConstructionSite` with progress 0.0092 at tick 591 and `FinishedStructure` by tick 967. A research centre was also placed at (405, -90). | Two valid placements on one map; native simulation still validates placement. |
| Active ability | After an MCP move, `abi_com_retreat` was discovered as available and issued at tick 793. At tick 799 the squad reported `activeOrder: Retreat`, `activeState: Moving`; by tick 967 it had returned near headquarters at (378.062, -77.537). | One self-targeted ability. This does not validate every ability family or target type. |
| Upgrade | `upg_spm_infiltrat_cp` issued on squad 226 at tick 961. A later catalog showed `slotState: Installed` and the matching `slottedUpgrade`. | One upgrade; not every branch or faction. |
| Research | `res_spm_resistance_meleedamage_1` requested from research centre 412 at tick 1632; follow-up native catalog reported queue position 0. At tick 3137 it reported `isResearched: true`, queue position -1 and `already-researched`; native `ResearchCompleted` reached 1 by tick 3332. | One research option; its numerical combat effect was not independently measured. |
| Research recorder | Both paused and unpaused five-step runs produced 36 JSONL rows each with sixteen paired MCP calls and no tool errors. The corrected unpaused run retained generation 2, advanced ticks 2766 to 2801 and requisition 457.7492 to 470.8502. Native provenance and returned results matched throughout. | Finite recording validation, not deterministic stepping or learning quality. |

Live testing found and fixed an IL2CPP collection-interface issue in production cost reads and a mistaken treatment of absent optional conditions. The corrected runtime returned the native production catalog and executed the production/construction tests above. Native UI code treats an absent condition actor as no condition; genuine read failures still block action execution.

A final narrow guard also blocks research with native queue position zero or greater, including old handles obtained before research started. The native availability flag remains true because the game UI offers cancellation while work is queued; this bridge exposes starting only. This guard passed fixtures, including dispatch-time revalidation; it was added after the live action session and was not separately exercised in a second live battle.

The recorder preserves missing fields, limits, errors, call IDs and native provenance. Its audit found no session token, pipe address or personal path in this sample. Raw local trajectories are not distributed in the release.

### Automated coverage

- **47 server tests:** SDK schemas, capability discovery, bounded arguments, new observations/actions, cancellation, serialization, credential redaction and diagnostics.
- **95 plugin/transport fixtures:** real Windows C# pipe/Node interoperability, original order/pause safeguards, optional observations, visibility and work budgets, local-only production inspection, active progress, action catalogs, expiring single-use handles, native conditions/costs and deferred dispatch guards.
- **32 Python research tests:** finite recordings/scripts, generation changes, cancellation/uncertain outcomes, no automatic command retry, file/size limits and interoperability with the production Node MCP SDK server plus a fixture bridge.
- Standalone bundle and seven installer scenarios are exercised by the release build. Packaged build reports describe automated checks, not gameplay coverage.

Fixtures contain handwritten substitute types, not game code, and cannot reproduce every IL2CPP behavior. Tests passing does not establish exhaustive compatibility.

### Remaining limits

No complete-game bot, strategy model, training algorithm, reward function, deterministic simulation step/reset, campaign/menu control, full combat-event feed or navigation grid is included. A local or hosted model requires a separate MCP-capable host/policy. Passive abilities can be observed; they cannot be activated. Some active ability families and target modes remain unsupported and report blocked reasons.

Other maps, factions, builds, extended battles, combat effectiveness, damage/kills, repeated transitions, full fog behavior, multiplayer rejection in the actual game, clean-machine installs and coexistence with other mods remain unverified. Native acknowledgements mean submission; later observations establish the specific effects listed above.

## Historical validation: 0.1.0-alpha.1

The following records the earlier release only. Its unsupported-feature list is historical; 0.2.0 additions and limits are documented above.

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
