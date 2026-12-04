# Live smoke test

Record the release commit, game build, loader version, Windows version, and test time. Report each case as **passed**, **failed**, **not supported**, or **not run**. Unit tests and simulated bridge responses do not count as live game validation.

Completed observations and remaining gaps, separated by version, are in [VALIDATION.md](VALIDATION.md). This document is the procedure for reproducing and extending those checks, not a claim that every case below has passed.

## Connection and state

| Case | Expected evidence |
| --- | --- |
| Game closed | Status reports that the bridge is unavailable, with no fabricated snapshot. |
| Game startup | Plugin loads once and publishes the current process/session endpoint. |
| Main menu | Status works; match-specific tools accurately describe the absence of a match. |
| Offline match | Capabilities describe the actual bound operations for this session. |
| State read | Returned resources, player identity, and match fields agree with visible in-game facts. |
| Entity read | Returned entity IDs, ownership, and positions correspond to the chosen units. |
| Visibility restriction | A player-visible query does not invent or reveal unobserved enemies. |
| Event cursor | Event sequence ordering is stable, bounded reads work, and missing history is explicit. |

If a field is unavailable, it must be represented as unavailable rather than populated with zero or placeholder data that looks real.

## Supported commands

Run only commands reported as available by `dow4_get_capabilities`. Use one local unit in an offline test match and compare the returned acknowledgement with the actual game outcome. Resume the match before move, attack-move, attack or stop; ordinary native orders are discarded while paused.

| Case | Expected evidence |
| --- | --- |
| Move | Unit travels toward the requested valid destination. |
| Stop | Moving unit stops through the game's order system. |
| Attack-move | Unit moves and responds to an encountered visible enemy as the game's order defines. |
| Attack | Unit targets the selected visible enemy; invalid or stale targets are rejected. |
| Pause | Simulation visibly stops; state calls remain responsive. |
| Resume | Simulation resumes without leaving a hidden extra pause or speed change. |
| Order while paused | `GAME_PAUSED` is returned; selection, position, event journal and pause remain unchanged. |

Each action needs a before snapshot, tool result, and after observation. A successful RPC response alone is insufficient. If an action's outcome cannot be observed, mark its live behavior **not verified**.

Simulation stepping/reset and campaign/menu automation remain **not supported**. Attack movement alone does not verify damage, kills, target reacquisition or victory.

## Detailed observations and native actions (0.2)

1. Call `dow4_observe` with details and map. Check the shared native tick/generation, raw resources, local statistics and entity health against the game. Keep nulls, unavailable fields and truncation flags in the result.
2. Inspect an owned squad and structure. Check squad order/state, veterancy and applicable actors; members without an individual damage actor must not be assigned invented health.
3. Query `dow4_get_map`. Check native XY bounds and known resource/capture positions; do not interpret the polygon as a pathability grid or demand hidden opponents.
4. Discover `dow4_get_actions` for a fresh owned entity. Distinguish active, passive, hidden, unavailable and unsupported options. Confirm affordability and native condition reasons against the UI where practical.
5. For an available production, construction, research, upgrade or ability action, capture before state; call `dow4_perform_action` once with its handle/generation and required target; observe resources, progress, changed options and resulting entities/ability state afterward. Test retreat only if the discovered active native ability is eligible.
6. Verify expired/used handles, stale generations, lost ownership/visibility and paused commands reject without automatic retry. Some rejection cases are easier to establish in fixtures than in a live match.
7. Run a short read-only research recording. Check paired call/result rows, native tick provenance, bounded termination and errors. A frozen tick while paused is expected; wall-clock waits are not simulation steps.

Catalog presence alone is **not** gameplay completion proof. Report each category separately and retain failed/inconclusive attempts in the evidence.

## Rejection and lifecycle

- Reject an unknown entity, an enemy-controlled entity, a stale ID from a previous match, and an invalid target.
- Reject invalid coordinates, unsupported order kinds, oversized batches, and unsupported commands.
- Confirm control refuses a session for which the required offline/match checks are unavailable.
- Disconnect the client during a pending request; the game must remain responsive and work must expire safely.
- Close the match, load another match, then call state again. Old entities and commands must not cross the session boundary.
- Restart the game. The old session token/endpoint must not become a valid connection to the new session.
- Stop the MCP server and remove this plugin with the game closed. Confirm the game still launches and other mods remain present.

## Release evidence

Save a concise redacted results table with the release. Link to it from the release notes. Publish claims only for the scenarios that passed; retain **not supported** and **not run** entries instead of silently dropping them.
