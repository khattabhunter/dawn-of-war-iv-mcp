using System.Text.Json;
using Assets.Code.Entities;
using DawnOfWarIV.McpBridge;
using KingArt.BattleLib.Actors;
using KingArt.BattleLib.Abilities;
using KingArt.BattleLib.Resources;
using KingArt.GameCore;
using KingArt.GameLib;
using KingArt.Spatial;
using KingArt.TimeScale;

public static class ActionTests
{
    private sealed record Fixture(Game Game, EntityService Entities, TimeScaleManager Time, GameAdapter Adapter, MainThreadQueue Queue);
    private static Fixture NewFixture()
    {
        var game = new Game(); var entities = new EntityService(); var time = new TimeScaleManager();
        ServiceLocator.Services[typeof(Game)] = game;
        ServiceLocator.Services[typeof(EntityService)] = entities;
        ServiceLocator.Services[typeof(SpatialService)] = new SpatialService();
        var producer = new NativeProducer(); producer.ProductionOptions.Items.Add(new NativeOption());
        game.BattleView.ProductionSystemActor.Producers[11] = producer;
        game.BattleView.ResearchSystemActor.Options[11] = new NativeResearchOptions {
            ResearchOptions = new() { new NativeOption { ModelId = 200, Identifier = "fixture_research" } } };
        var upgrades = new NativeUpgradeOptions();
        upgrades.UpgradeSlots.Add(new NativeUpgradeSlot { UpgradeOptions = new() { new NativeOption { ModelId = 300, Identifier = "fixture_upgrade" } } });
        game.BattleView.UpgradeSystemActor.Options[11] = upgrades;
        game.BattleView.ConstructionSystemActor.EntityOptions[11] = new() { new NativeOption { ModelId = 350, Identifier = "fixture_building" } };
        game.BattleView.AbilitySystemActor.Abilities[11] = new() {
            new BuffAbilityActor(), new RetreatAbilityActor(),
            new BuffAbilityActor { AbilityId = (KingArt.BattleLib.Systems.AbilityId)403, Identifier = "fixture_passive", Execution = AbilityExecution.Passive }
        };
        var adapter = new GameAdapter(_ => { }, allowControl: true); adapter.ObserveTimeManager(time);
        return new(game, entities, time, adapter, new MainThreadQueue());
    }
    private static JsonElement J(object value) => JsonSerializer.SerializeToElement(value);
    private static JsonElement Catalog(Fixture f, int limit = 64) => J(f.Adapter.Execute("game.actions", J(new { entityId = 11, limit })));
    private static string Handle(Fixture f, string kind, string? identifier = null) => Catalog(f).GetProperty("actions").EnumerateArray()
        .First(a => a.GetProperty("kind").GetString() == kind && (identifier == null || a.GetProperty("identifier").GetString() == identifier))
        .GetProperty("actionId").GetString()!;
    private static Task<object> Queue(Fixture f, object args, CancellationToken token = default) =>
        f.Queue.EnqueueOperation(() => f.Adapter.CreateOperation("game.perform_action", J(args)), token);
    private static void Check(bool value, string why) { if (!value) throw new Exception(why); }
    private static async Task Reject(Task<object> task, string code)
    {
        try { await task.WaitAsync(TimeSpan.FromSeconds(1)); throw new Exception("Expected " + code); }
        catch (BridgeException ex) { Check(ex.Code == code, $"Expected {code}, got {ex.Code}"); }
        catch (OperationCanceledException) when (code == "CANCELLED") { }
    }
    public static async Task Run(Func<string, Func<Task>, Task> test)
    {
        await test("read-only build never advertises or dispatches native gameplay actions", () => {
            var f = NewFixture(); var adapter = new GameAdapter(_ => { });
            Check(adapter.CanReadActions && !adapter.CanPerformActions && !adapter.Methods.Contains("game.perform_action"), "Read-only adapter exposed execution.");
            try { adapter.CreateOperation("game.perform_action", J(new { actionId = Handle(f, "produce"), expectedBattleGeneration = 7 })); throw new Exception("Expected read-only rejection"); }
            catch (BridgeException ex) { Check(ex.Code == "NOT_SUPPORTED", "Wrong read-only rejection"); }
            Check(f.Game.NativeActions.Count == 0, "Read-only action dispatched.");
            return Task.CompletedTask;
        });
        await test("invisible active abilities cannot be executed through a discovered handle", async () => {
            var f = NewFixture(); var id = Handle(f, "ability", "fixture_native_buff");
            f.Game.BattleView.AbilitySystemActor.Abilities[11][0].Visible = false;
            var action = Catalog(f).GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("identifier").GetString() == "fixture_native_buff");
            Check(!action.GetProperty("available").GetBoolean() && action.GetProperty("blockedReasons").EnumerateArray().Any(x => x.GetString() == "ability-not-visible"), "Invisible active ability remained available.");
            var task = Queue(f, new { actionId = id, expectedBattleGeneration = 7 }); f.Queue.Drain(); await Reject(task, "ACTION_UNAVAILABLE");
            Check(f.Game.PendingSelectionCount == 0 && f.Game.NativeActions.Count == 0, "Invisible ability changed state.");
        });
        await test("oversized costs and conditions fail closed instead of evaluating affordable valid prefixes", async () => {
            foreach (var costs in new[] { true, false }) {
                var f = NewFixture(); var id = Handle(f, "produce"); var option = f.Game.BattleView.ProductionSystemActor.Producers[11].ProductionOptions.Items[0];
                if (costs) option.BuildCost = Enumerable.Range(0, 65).Select(i => new ResourceCost(KingArt.BattleLib.Resources.ResourceType.Requisition, i == 64 ? 1000 : 0)).ToArray();
                else for (var i = 0; i < 129; i++) option.ConditionsActor.Conditions.Add(new NativeCondition { IsValid = i != 128 });
                var catalog = Catalog(f);
                Check(catalog.GetProperty("unavailableFields").EnumerateArray().Any(x => x.GetProperty("category").GetString() == "produce"), "Oversized semantic inputs were silently accepted.");
                var task = Queue(f, new { actionId = id, expectedBattleGeneration = 7 }); f.Queue.Drain(); await Reject(task, "ACTION_UNAVAILABLE");
                Check(f.Game.NativeActions.Count == 0, "Action executed using a truncated eligibility list.");
            }
        });
        await test("production costs support IL2CPP read-only interface proxies without CLR inherited Count", () => {
            var f = NewFixture(); var option = f.Game.BattleView.ProductionSystemActor.Producers[11].ProductionOptions.Items[0];
            option.BuildCost = new Il2CppSystem.Collections.Generic.IReadOnlyList<ResourceCost>(new ResourceCost(KingArt.BattleLib.Resources.ResourceType.Requisition, 25));
            var catalog = Catalog(f); var action = catalog.GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("kind").GetString() == "produce");
            Check(action.GetProperty("costs")[0].GetProperty("amount").GetDouble() == 25 && action.GetProperty("available").GetBoolean(), "Native read-only cost proxy was lost.");
            Check(catalog.GetProperty("unavailableFields").GetArrayLength() == 0, catalog.GetRawText());
            return Task.CompletedTask;
        });
        await test("absent optional native conditions follow audited UI semantics without invented validity", () => {
            var f = NewFixture();
            f.Game.BattleView.ProductionSystemActor.Producers[11].ProductionOptions.Items[0].ConditionsActor = null!;
            f.Game.BattleView.ResearchSystemActor.Options[11].ResearchOptions[0].GlobalConditionsActor = null!;
            f.Game.BattleView.ResearchSystemActor.Options[11].ResearchOptions[0].LocalConditionsActor = null!;
            f.Game.BattleView.UpgradeSystemActor.Options[11].UpgradeSlots[0].UpgradeOptions[0].ConditionsActor = null!;
            f.Game.BattleView.ConstructionSystemActor.EntityOptions[11][0].ConditionsActor = null!;
            foreach (var action in Catalog(f).GetProperty("actions").EnumerateArray().Where(a => a.GetProperty("kind").GetString() != "ability"))
                Check(action.GetProperty("available").GetBoolean(), action.GetRawText());
            var production = Catalog(f).GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("kind").GetString() == "produce");
            Check(!production.GetProperty("ConditionsActor").GetProperty("present").GetBoolean() && production.GetProperty("ConditionsActor").GetProperty("allValid").ValueKind == JsonValueKind.Null, "Absent conditions were fabricated.");
            return Task.CompletedTask;
        });
        await test("native nested action catalogs cap inspection work and explicitly report truncation", () => {
            var f = NewFixture(); var slots = f.Game.BattleView.UpgradeSystemActor.Options[11].UpgradeSlots; slots.Clear();
            for (var s = 0; s < 64; s++) slots.Add(new NativeUpgradeSlot { Id = s, UpgradeOptions = Enumerable.Range(0, 1000).Select(i => new NativeOption { ModelId = i, Identifier = "option_" + i }).ToList() });
            var catalog = Catalog(f, 256);
            Check(catalog.GetProperty("truncated").GetBoolean(), "Large native source was silently truncated.");
            Check(catalog.GetProperty("unavailableFields").EnumerateArray().Any(x => x.GetProperty("category").GetString() == "upgrade" && x.GetProperty("reason").GetString() == "native-options-truncated"), "Missing category limit reason.");
            Check(f.Game.BattleView.ResourceSystemActor.AffordabilityReads <= 260, "Nested collection performed unbounded native reads.");
            return Task.CompletedTask;
        });
        await test("action catalog exposes native options, costs, provenance and passive abilities", () => {
            var f = NewFixture(); var catalog = Catalog(f);
            Check(f.Adapter.CanReadActions && f.Adapter.CanPerformActions, "Native action bindings unavailable.");
            Check(catalog.GetProperty("schemaVersion").GetInt32() == 1 && catalog.GetProperty("source").GetString() == "native", "Missing provenance.");
            Check(catalog.GetProperty("unavailableFields").GetArrayLength() == 0, catalog.GetRawText());
            var actions = catalog.GetProperty("actions").EnumerateArray().ToArray();
            Check(actions.Select(a => a.GetProperty("kind").GetString()).Distinct().Count() == 5, "Not all native catalogs discovered.");
            var production = actions.Single(a => a.GetProperty("kind").GetString() == "produce");
            Check(production.GetProperty("costs")[0].GetProperty("amount").GetDouble() == 20, "Native cost changed.");
            var passive = actions.Single(a => a.GetProperty("identifier").GetString() == "fixture_passive");
            Check(passive.GetProperty("passive").GetBoolean() && !passive.GetProperty("triggerable").GetBoolean() && !passive.GetProperty("available").GetBoolean(), "Passive exposed as executable.");
            Check(Catalog(f, 1).GetProperty("truncated").GetBoolean(), "Bounded catalog did not report truncation.");
            return Task.CompletedTask;
        });
        await test("explicit production research and upgrades use observed IDs without changing selection", async () => {
            foreach (var kind in new[] { "produce", "research", "upgrade" }) {
                var f = NewFixture(); var id = Handle(f, kind);
                var task = Queue(f, new { actionId = id, expectedBattleGeneration = 7 });
                f.Queue.Drain(); var receipt = J(await task);
                Check(receipt.GetProperty("status").GetString() == "queued", "Missing native receipt.");
                Check(f.Game.NativeActions.Count == 1 && f.Game.NativeActions[0].Kind == kind && f.Game.NativeActions[0].EntityId == 11, "Wrong native dispatch.");
                Check(f.Game.PendingSelectionCount == 0, "Explicit entity action changed selection.");
                var replay = Queue(f, new { actionId = id, expectedBattleGeneration = 7 }); f.Queue.Drain();
                await Reject(replay, "ACTION_EXPIRED"); Check(f.Game.NativeActions.Count == 1, "Handle executed twice.");
            }
        });
        await test("construction waits for a later tick and actual selected builder", async () => {
            var f = NewFixture(); var id = Handle(f, "construct");
            var task = Queue(f, new { actionId = id, expectedBattleGeneration = 7, position = new { x = 30f, y = -5f } });
            f.Queue.Drain(); Check(!task.IsCompleted && f.Game.NativeActions.Count == 0, "Construction dispatched before selection.");
            f.Game.ApplySelectionActions(); f.Queue.Drain(); Check(!task.IsCompleted, "Same-tick selection was accepted.");
            f.Game.AdvanceTick(); f.Queue.Drain(); await task;
            Check(f.Game.NativeActions.Single().EntityId == 11, "Wrong constructor selected.");
        });
        await test("native affordability sums duplicate costs and is revalidated before execution", async () => {
            var f = NewFixture(); var option = f.Game.BattleView.ProductionSystemActor.Producers[11].ProductionOptions.Items[0];
            option.BuildCost = new[] { new ResourceCost(KingArt.BattleLib.Resources.ResourceType.Requisition, 60), new ResourceCost(KingArt.BattleLib.Resources.ResourceType.Requisition, 60) };
            var action = Catalog(f).GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("kind").GetString() == "produce");
            Check(!action.GetProperty("available").GetBoolean(), "Duplicate costs were not summed.");
            option.BuildCost = new[] { new ResourceCost(KingArt.BattleLib.Resources.ResourceType.Requisition, 20) };
            var id = Handle(f, "produce"); f.Game.BattleView.ResourceSystemActor.ActionBudget = 0;
            var task = Queue(f, new { actionId = id, expectedBattleGeneration = 7 }); f.Queue.Drain();
            await Reject(task, "ACTION_UNAVAILABLE"); Check(f.Game.NativeActions.Count == 0, "Unaffordable command dispatched.");
        });
        await test("native condition research and upgrade slot invalidation prevents dispatch", async () => {
            foreach (var kind in new[] { "produce", "research", "upgrade" }) {
                var f = NewFixture(); var id = Handle(f, kind);
                if (kind == "produce") f.Game.BattleView.ProductionSystemActor.Producers[11].ProductionOptions.Items[0].ConditionsActor.AllValid = false;
                if (kind == "research") f.Game.BattleView.ResearchSystemActor.Options[11].ResearchOptions[0].IsResearched = true;
                if (kind == "upgrade") f.Game.BattleView.UpgradeSystemActor.Options[11].UpgradeSlots[0].SlotState = "Installed";
                var task = Queue(f, new { actionId = id, expectedBattleGeneration = 7 }); f.Queue.Drain();
                await Reject(task, "ACTION_UNAVAILABLE"); Check(f.Game.NativeActions.Count == 0, "Unavailable action dispatched.");
            }
        });
        await test("active and queued native research cannot be started again despite IsAvailable", async () => {
            foreach (var queuePosition in new[] { 0, 1, 4 }) {
                var f = NewFixture(); var id = Handle(f, "research");
                var option = f.Game.BattleView.ResearchSystemActor.Options[11].ResearchOptions[0];
                option.QueuePosition = queuePosition;
                Check(option.IsAvailable && !option.IsOtherResearching && !option.IsResearched, "Fixture must match native in-progress availability flags.");
                var action = Catalog(f).GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("kind").GetString() == "research");
                Check(action.GetProperty("queuePosition").GetInt32() == queuePosition && !action.GetProperty("available").GetBoolean(), "Queued research remained available.");
                Check(action.GetProperty("blockedReasons").EnumerateArray().Any(x => x.GetString() == "research-already-queued"), "Queue blocker was not explicit.");
                var task = Queue(f, new { actionId = id, expectedBattleGeneration = 7 }); f.Queue.Drain();
                await Reject(task, "ACTION_UNAVAILABLE");
                Check(f.Game.NativeActions.Count == 0, "Stale pre-queue handle submitted duplicate research.");
            }
        });
        await test("action handles are generation bound and reject invented identifiers", async () => {
            var f = NewFixture(); var id = Handle(f, "produce");
            var wrong = Queue(f, new { actionId = id, expectedBattleGeneration = 8 }); f.Queue.Drain(); await Reject(wrong, "STALE_BATTLE");
            var madeUp = Queue(f, new { actionId = new string('a', 32), expectedBattleGeneration = 7 }); f.Queue.Drain(); await Reject(madeUp, "ACTION_EXPIRED");
            var malformed = Queue(f, new { actionId = id, expectedBattleGeneration = "7" }); f.Queue.Drain(); await Reject(malformed, "BAD_REQUEST");
            Check(f.Game.NativeActions.Count == 0, "Invalid handle dispatched.");
        });
        await test("self abilities and retreat dispatch only after confirmed selection", async () => {
            foreach (var identifier in new[] { "fixture_native_buff", "fixture_retreat" }) {
                var f = NewFixture(); var id = Handle(f, "ability", identifier);
                var task = Queue(f, new { actionId = id, expectedBattleGeneration = 7 }); f.Queue.Drain();
                Check(!task.IsCompleted && f.Game.NativeActions.Count == 0, "Ability dispatched early.");
                f.Game.AdvanceTick(); f.Queue.Drain(); await task;
                Check(f.Game.NativeActions.Single().Kind == "ability" && f.Game.NativeActions[0].EntityId == 11, "Wrong ability owner.");
            }
        });
        await test("passive abilities cannot be triggered even with a valid discovered handle", async () => {
            var f = NewFixture(); var id = Handle(f, "ability", "fixture_passive");
            var task = Queue(f, new { actionId = id, expectedBattleGeneration = 7 }); f.Queue.Drain();
            await Reject(task, "ACTION_UNAVAILABLE"); Check(f.Game.PendingSelectionCount == 0 && f.Game.NativeActions.Count == 0, "Passive mutated state.");
        });
        await test("ability targets are relation checked and revalidated after selection", async () => {
            var f = NewFixture(); f.Game.BattleView.AbilitySystemActor.Abilities[11][0].TargetType = AbilityTargetType.Enemy;
            var id = Handle(f, "ability", "fixture_native_buff");
            var invalid = Queue(f, new { actionId = id, expectedBattleGeneration = 7, targetId = 31 }); f.Queue.Drain(); await Reject(invalid, "INVALID_TARGET");
            var pending = Queue(f, new { actionId = id, expectedBattleGeneration = 7, targetId = 21 }); f.Queue.Drain();
            f.Entities.Items[21] = f.Entities.Items[21] with { Visible = false }; f.Game.AdvanceTick(); f.Queue.Drain();
            await Reject(pending, "INVALID_TARGET"); Check(f.Game.NativeActions.Count == 0, "Ability used stale target.");
        });
        await test("action cancellation and battle replacement prevent delayed native calls", async () => {
            foreach (var cancel in new[] { true, false }) {
                var f = NewFixture(); using var stop = new CancellationTokenSource();
                var id = Handle(f, "ability", "fixture_native_buff");
                var task = Queue(f, new { actionId = id, expectedBattleGeneration = 7 }, stop.Token); f.Queue.Drain();
                if (cancel) stop.Cancel(); else f.Game.CurrentGameID = "replacement";
                f.Game.AdvanceTick(); f.Queue.Drain(); await Reject(task, cancel ? "CANCELLED" : "STALE_BATTLE");
                Check(f.Game.NativeActions.Count == 0, "Abandoned action dispatched late.");
            }
        });
        await test("paused or failed native actions never emit a success event", async () => {
            foreach (var paused in new[] { true, false }) {
                var f = NewFixture(); var id = Handle(f, "produce");
                if (paused) f.Adapter.Execute("game.pause", J(new { paused = true })); else f.Game.ThrowOnNativeAction = true;
                var before = J(f.Adapter.Execute("game.state", J(new { }))).GetProperty("eventSequence").GetInt64();
                var task = Queue(f, new { actionId = id, expectedBattleGeneration = 7 }); f.Queue.Drain();
                await Reject(task, paused ? "GAME_PAUSED" : "GAME_API_ERROR");
                Check(J(f.Adapter.Execute("game.state", J(new { }))).GetProperty("eventSequence").GetInt64() == before, "Failure emitted success event.");
            }
        });
    }
}
