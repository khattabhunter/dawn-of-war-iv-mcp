# Plugin transport tests

These tests compile the production `BridgeProtocol.cs` and `GameAdapter.cs` into a .NET 10 console harness. They do not load or redistribute game binaries, metadata, BepInEx, or generated IL2CPP interop.

Run on Windows, after building `server/dist`:

```powershell
cd plugin-tests
dotnet run --project PluginTests.csproj --configuration Release
```

The run writes `plugin-tests/plugin-test-results.json` and returns a nonzero exit code if any check fails. Test assets are resolved from the build output's source checkout, so `dotnet run --project plugin-tests/PluginTests.csproj --configuration Release` also works from the repository root. It uses an isolated discovery directory beneath its own build output; it does not alter the real game's bridge discovery file.

The suite exercises the real C# named-pipe server, including a call from the production Node.js `BridgeClient`. It checks authentication, request/response bounds, request-ID replay behavior, queue limits and expiry, disconnection cancellation, malformed input, and adapter control gates.

The small `fixtures` projects are independently written ordinary .NET assemblies with the API shapes required by the adapter. They establish control-flow behavior for offline/ownership/visibility/generation/pause guards. They do **not** prove that these signatures bind in IL2CPP, that an in-game order succeeds, or that an actual game uses exactly the fixture's semantics.

The entity-service fixture models its nullable entity-type filter as a reference proxy with a public default constructor and `HasValue == false`. It rejects a null reference, covering the argument shape required by the inspected generated IL2CPP wrapper. This is still a fixture-level regression check, not a test of the native marshaller.

The selection fixture queues `Select` actions without changing the current selection until the test explicitly applies them. It exposes `BattleView.GetSelectionActor(playerId).SelectedEntities` as a public list field, and native command fixtures capture that list at dispatch. This reproduces the ordering hazard where a first order could otherwise capture an empty or previous selection. Tests require both a later tick and exact selected-ID equality, keep conflicting orders serialized, and verify cancellation, timeout, pause, session changes and entity invalidation before deferred dispatch. No completion acknowledgement or success event may precede native command invocation.

The Windows current-user-only pipe flag is exercised for a same-user client. Access from another Windows account is not tested by this suite. Live game and cross-account validation must be recorded separately.

The selection timeout case waits slightly more than 3 seconds, and the queue expiry case waits slightly more than 12 seconds. The run does not need a game instance.
