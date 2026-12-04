using System.Text.Json;
using DawnOfWarIV.McpBridge;
using KingArt.GameLib;

internal static class ObservationTests
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Reject(Action action, string code)
    {
        try { action(); throw new Exception("Expected observation rejection " + code); }
        catch (BridgeException error) { Check(error.Code == code, $"Expected {code}, got {error.Code}"); }
    }
    private static JsonElement Details(JsonElement reply) => reply.GetProperty("entity").GetProperty("details");
    private static bool Unavailable(JsonElement value, string field) => value.GetProperty("unavailableFields").EnumerateArray().Any(item => item.GetString() == field);
    private static void Provenance(JsonElement reply, ObservationFixture fixture)
    {
        Check(reply.GetProperty("schemaVersion").GetInt32() == 1, "Observation schema version missing.");
        Check(reply.GetProperty("source").GetString() == "native", "Source provenance must describe the native API.");
        Check(reply.GetProperty("battleGeneration").GetInt64() == fixture.Game.BattleGeneration, "Generation provenance is stale.");
        Check(reply.GetProperty("tick").GetInt32() == fixture.Game.BattleView.CurrentTick, "Tick provenance is stale.");
        Check(reply.GetProperty("perspective").GetString() == "local-player", "Perspective missing.");
        Check(reply.GetProperty("visibilityPolicy").GetString() == "owned-or-currently-visible", "Visibility policy missing.");
        Check(DateTimeOffset.TryParse(reply.GetProperty("capturedAt").GetString(), out _), "Capture timestamp invalid.");
    }

    public static async Task Run(Func<string, Func<Task>, Task> test)
    {
        async Task Case(string name, Action action) => await test(name, () => { action(); return Task.CompletedTask; });

        await Case("entity inspection carries native provenance and typed actor metrics", () =>
        {
            var f = new ObservationFixture();
            var reply = f.Call("game.inspect_entity", new { entityId = 11, expectedBattleGeneration = 7 });
            Provenance(reply, f);
            var entity = reply.GetProperty("entity"); var details = Details(reply);
            Check(entity.GetProperty("id").GetInt32() == 11 && entity.GetProperty("isLocal").GetBoolean(), "Incorrect inspected entity.");
            Check(entity.GetProperty("position").GetProperty("x").GetDouble() == 11, "Native coordinate changed.");
            Check(entity.GetProperty("visionRange").GetDouble() == 30, "Vision range was not read from the entity API.");
            Check(details.GetProperty("damageModel").GetProperty("currentHealth").GetDouble() == 75, "Current health missing.");
            Check(details.GetProperty("damageModel").GetProperty("maxHealth").GetDouble() == 100, "Maximum health missing.");
            Check(details.GetProperty("unit").GetProperty("activeOrder").GetString() == "Move", "Native order enum not retained.");
            Check(details.GetProperty("unit").GetProperty("activeCombatRange").ValueKind == JsonValueKind.Number, "Combat range must remain numeric.");
            Check(details.GetProperty("veterancy").GetProperty("currentLevel").GetDouble() == 2, "Veterancy value missing.");
            Check(details.GetProperty("buffs").GetProperty("entries")[0].GetProperty("durationRatio").GetDouble() == .5, "Native option duration ratio missing.");
            Check(f.Game.Calls.Count == 0, "Reading entity details issued a native order.");
        });

        await Case("entity details filter hidden members and targets before reading their damage actors", () =>
        {
            var f = new ObservationFixture();
            var reply = f.Call("game.inspect_entity", new { entityId = 11 });
            var unit = Details(reply).GetProperty("unit");
            var members = unit.GetProperty("members").EnumerateArray().Select(item => item.GetInt32()).ToArray();
            Check(members.SequenceEqual(new[] { ObservationFixture.OwnMemberId, 21 }), "Owned or visible members were filtered incorrectly.");
            Check(unit.GetProperty("attackTargets").EnumerateArray().Select(item => item.GetInt32()).SequenceEqual(new[] { 21 }), "A hidden attack target was exposed.");
            Check(unit.GetProperty("memberDamageModels").GetArrayLength() == 2, "Member damage list includes a hidden entity.");
            Check(!f.Combat.InspectedIds.Contains(ObservationFixture.HiddenMemberId), "Hidden member damage actor was read before filtering.");
            Check(!reply.GetRawText().Contains(ObservationFixture.HiddenMemberId.ToString()), "Hidden member identifier leaked into the response.");
            Check(!reply.GetRawText().Contains("987654"), "Hidden member health leaked into the response.");
        });

        await Case("hidden and missing entity inspection rejects before optional native actor reads", () =>
        {
            var f = new ObservationFixture();
            foreach (var id in new[] { 22, ObservationFixture.HiddenMemberId, 999999 })
                Reject(() => f.Call("game.inspect_entity", new { entityId = id }), "INVALID_ENTITY");
            Check(f.Combat.InspectedIds.Count == 0, "Rejected entity was inspected internally.");
        });

        await Case("inapplicable actors remain null without claiming binding failures or zero metrics", () =>
        {
            var f = new ObservationFixture();
            var details = Details(f.Call("game.inspect_entity", new { entityId = 31 }));
            foreach (var key in new[] { "damageModel", "unit", "structure", "veterancy", "conquerable", "resourceProduction" })
                Check(details.GetProperty(key).ValueKind == JsonValueKind.Null, "Absent actor must remain null: " + key);
            Check(details.GetProperty("unavailableFields").GetArrayLength() == 0, "Inapplicable actor was mislabeled as a failed binding.");
            Check(details.GetProperty("buffs").GetProperty("entries").GetArrayLength() == 0, "Absent buffs should be an empty known list.");
        });

        await Case("missing optional component methods do not break inspection or core entity listing", () =>
        {
            var f = new ObservationFixture();
            f.Game.BattleView.CombatSystemActor = new object();
            var reply = f.Call("game.inspect_entity", new { entityId = 11 }); var details = Details(reply);
            Check(details.GetProperty("damageModel").ValueKind == JsonValueKind.Null, "Missing combat API must not invent damage metrics.");
            Check(Unavailable(details, "damageModel"), "Missing optional API must be reported.");
            Check(details.GetProperty("unit").ValueKind == JsonValueKind.Object, "One missing component broke unrelated details.");
            Check(f.Call("game.entities", new { owner = "local", limit = 1 }).GetProperty("entities").GetArrayLength() == 1, "Optional observation failure broke legacy entity reads.");
        });

        await Case("null optional native components degrade to unavailable fields instead of crashing core reads", () =>
        {
            var f = new ObservationFixture();
            f.Game.BattleView.UnitSystemActor = null!;
            f.Game.BattleView.NavigationSystemActor = null!;
            var reply = f.Call("game.inspect_entity", new { entityId = 11 }); var details = Details(reply);
            Check(details.GetProperty("unit").ValueKind == JsonValueKind.Null && Unavailable(details, "unit"), "Null optional unit system must be explicit unavailable data.");
            var map = f.Call("game.map", new { });
            Check(map.GetProperty("playableArea").ValueKind == JsonValueKind.Null && Unavailable(map, "playableArea"), "Null navigation system must not crash the map observation.");
            Check(map.GetProperty("bounds").ValueKind == JsonValueKind.Null, "No boundary means no inferred bounds.");
        });

        await Case("throwing optional native actor reads are isolated and reported", () =>
        {
            var f = new ObservationFixture(); f.Combat.ThrowOnLookup = true;
            var details = Details(f.Call("game.inspect_entity", new { entityId = 11 }));
            Check(details.GetProperty("damageModel").ValueKind == JsonValueKind.Null && Unavailable(details, "damageModel"), "Native optional exception was not isolated.");
            Check(details.GetProperty("veterancy").GetProperty("currentLevel").GetDouble() == 2, "Unrelated metrics disappeared after optional failure.");
        });

        await Case("non-finite native metrics serialize as null while actual zero stays zero", () =>
        {
            var f = new ObservationFixture();
            f.Combat.Items[11].CurrentHealth = float.NaN;
            f.Combat.Items[11].MaxHealth = float.PositiveInfinity;
            f.Combat.Items[11].Armor = float.NegativeInfinity;
            f.Combat.Items[11].DamageTaken = 0;
            var damage = Details(f.Call("game.inspect_entity", new { entityId = 11 })).GetProperty("damageModel");
            foreach (var key in new[] { "currentHealth", "maxHealth", "armor" }) Check(damage.GetProperty(key).ValueKind == JsonValueKind.Null, "Non-finite value was not null: " + key);
            Check(damage.GetProperty("damageTaken").GetDouble() == 0, "A real zero value was replaced.");
        });

        await Case("map exposes bounded native XY geometry and only owned or visible resource locations", () =>
        {
            var f = new ObservationFixture(); var map = f.Call("game.map", new { expectedBattleGeneration = 7 });
            Provenance(map, f);
            Check(map.GetProperty("playableArea").GetArrayLength() == 4, "Native boundary vertices missing.");
            var bounds = map.GetProperty("bounds");
            Check(bounds.GetProperty("minX").GetDouble() == -40 && bounds.GetProperty("maxX").GetDouble() == 80, "Map X bounds changed.");
            Check(bounds.GetProperty("minY").GetDouble() == -20 && bounds.GetProperty("maxY").GetDouble() == 60, "Native Y was interpreted as world Z.");
            var locations = map.GetProperty("locations").EnumerateArray().Select(item => item.GetProperty("id").GetInt32()).ToArray();
            Check(locations.Order().SequenceEqual(new[] { 12, 21 }), "Hidden resource/capture locations leaked or visible ones disappeared.");
            Check(!map.GetRawText().Contains(ObservationFixture.HiddenMemberId.ToString()), "Hidden location identifier leaked.");
            Check(!map.GetProperty("locationsTruncated").GetBoolean(), "Small complete location list was marked truncated.");
        });

        await Case("oversized and non-finite map boundaries never become a false partial polygon or guessed bounds", () =>
        {
            var f = new ObservationFixture();
            f.Navigation.PlayableArea = Enumerable.Range(0, 513).Select(i => new Vectrics.Vector2D(i, i)).ToArray();
            var oversized = f.Call("game.map", new { });
            Check(oversized.GetProperty("playableArea").ValueKind == JsonValueKind.Null && oversized.GetProperty("bounds").ValueKind == JsonValueKind.Null, "Oversized boundary was silently truncated into false geometry.");
            Check(Unavailable(oversized, "playableArea"), "Oversized geometry limitation was omitted.");
            f.Navigation.PlayableArea = new[] { new Vectrics.Vector2D(0, 0), new Vectrics.Vector2D(float.NaN, 4) };
            var nonfinite = f.Call("game.map", new { });
            Check(nonfinite.GetProperty("playableArea")[1].GetProperty("x").ValueKind == JsonValueKind.Null, "Non-finite geometry became a guessed coordinate.");
            Check(nonfinite.GetProperty("bounds").ValueKind == JsonValueKind.Null, "Invalid geometry produced authoritative bounds.");
        });

        await Case("map location output caps at 256 with an explicit truncation indicator", () =>
        {
            var f = new ObservationFixture();
            for (var i = 2000; i < 2300; i++)
            {
                f.Entities.Items[i] = new(i, true, true, false);
                f.Game.BattleView.ResourceSystemActor.Producers[i] = new() { EntityId = i };
            }
            var map = f.Call("game.map", new { });
            Check(map.GetProperty("locations").GetArrayLength() == 256, "Location response bound not enforced.");
            Check(map.GetProperty("locationsTruncated").GetBoolean(), "Location truncation was hidden from the client.");
        });

        await Case("combined observation preserves one native tick and generation across state and map", () =>
        {
            var f = new ObservationFixture(); f.Game.BattleView.CurrentTick = 4321;
            var reply = f.Call("game.observe", new { expectedBattleGeneration = 7 }); Provenance(reply, f);
            Check(reply.GetProperty("atomic").GetBoolean(), "Combined observation scope not declared.");
            Check(reply.GetProperty("owner").GetString() == "local", "Default perspective is not local ownership.");
            foreach (var name in new[] { "state", "map" })
            {
                Check(reply.GetProperty(name).GetProperty("tick").GetInt32() == 4321, "Nested observation tick differs: " + name);
                Check(reply.GetProperty(name).GetProperty("battleGeneration").GetInt64() == 7, "Nested generation differs: " + name);
            }
            Check(reply.GetProperty("entities").EnumerateArray().All(item => item.GetProperty("isLocal").GetBoolean() && item.TryGetProperty("details", out _)), "Default entity detail/ownership behavior changed.");
            Check(reply.GetProperty("statistics").GetProperty("localPlayer").GetProperty("DamageDealt").GetDouble() == 42, "Native cumulative statistic missing.");
            Check(f.Game.BattleView.CurrentTick == 4321 && f.Game.Calls.Count == 0, "Observation advanced or mutated the fixture game.");
        });

        await Case("combined observation honors entity limits and optional detail/map flags", () =>
        {
            var f = new ObservationFixture();
            var reply = f.Call("game.observe", new { owner = "visible", limit = 2, includeDetails = false, includeMap = false });
            Check(reply.GetProperty("entities").GetArrayLength() == 2 && reply.GetProperty("truncated").GetBoolean(), "Requested entity limit/truncation not respected.");
            Check(!reply.TryGetProperty("map", out _), "Disabled map was still queried.");
            Check(reply.GetProperty("entities").EnumerateArray().All(item => !item.TryGetProperty("details", out _)), "Disabled details were still emitted.");
            Check(f.Combat.InspectedIds.Count == 0, "Disabled details still accessed damage actors.");
        });

        await Case("observation limits, flags, ownership and stale generation fail before reading actors", () =>
        {
            var f = new ObservationFixture();
            foreach (var args in new object[] { new { limit = 0 }, new { limit = 201 }, new { owner = "all" }, new { owner = 1 }, new { includeDetails = "true" }, new { includeMap = 1 } })
                Reject(() => f.Call("game.observe", args), "BAD_REQUEST");
            Reject(() => f.Call("game.inspect_entity", new { entityId = -1 }), "BAD_REQUEST");
            Reject(() => f.Call("game.inspect_entity", new { }), "BAD_REQUEST");
            foreach (var method in new[] { "game.inspect_entity", "game.map", "game.observe" })
                Reject(() => f.Call(method, new { entityId = 11, expectedBattleGeneration = 6 }), "STALE_BATTLE");
            Check(f.Combat.InspectedIds.Count == 0, "Invalid or stale observation reached actor inspection.");
        });

        await Case("member and buff collections are independently bounded and avoid hidden affected IDs", () =>
        {
            var f = new ObservationFixture();
            f.Units.Items[11].MemberIds.Clear();
            for (var id = 3000; id < 3070; id++) { f.Entities.Items[id] = new(id, true, true, false); f.Units.Items[11].MemberIds.Add(id); }
            f.Buffs.Items[11] = Enumerable.Range(0, 70).Select(i => new ObservationBuffEntry { BuffIdentifier = "buff_" + i, AlteredEntityId = ObservationFixture.HiddenMemberId }).ToList();
            var details = Details(f.Call("game.inspect_entity", new { entityId = 11 }));
            Check(details.GetProperty("unit").GetProperty("members").GetArrayLength() == 64, "Member collection bound missing.");
            Check(details.GetProperty("unit").GetProperty("memberDamageModels").GetArrayLength() == 64, "Member damage output bound missing.");
            Check(details.GetProperty("unit").GetProperty("membersTruncated").GetBoolean(), "Member truncation was not explicit.");
            Check(!details.GetProperty("unit").GetProperty("attachedMembersTruncated").GetBoolean(), "An empty known attached-member list was marked truncated.");
            Check(details.GetProperty("buffs").GetProperty("entries").GetArrayLength() == 64 && details.GetProperty("buffs").GetProperty("truncated").GetBoolean(), "Buff bound/truncation missing.");
            Check(!details.GetRawText().Contains(ObservationFixture.HiddenMemberId.ToString()), "Buff internal affected identity leaked.");
        });

        await Case("hidden known-entity scans stop at 4096 source entries with explicit truncation", () =>
        {
            foreach (var method in new[] { "game.observe", "game.map", "game.entities" })
            {
                var f = new ObservationFixture(); f.Entities.Items.Clear();
                for (var id = 10000; id < 15000; id++) f.Entities.Items[id] = new(id, false, false, false);
                var reply = f.Call(method, new { owner = "visible", limit = 1, includeDetails = false, includeMap = false });
                Check(f.Entities.ExistenceCheckCount <= 4096, method + " scanned an excessive hidden-entity prefix.");
                Check(reply.GetProperty(method == "game.map" ? "locationsTruncated" : "truncated").GetBoolean(), method + " concealed the source-scan truncation.");
            }
        });

        await Case("nested membership scans cap source work and report an unread visible tail", () =>
        {
            var f = new ObservationFixture(); f.Units.Items[11].MemberIds.Clear();
            for (var id = 20000; id < 20300; id++) { f.Entities.Items[id] = new(id, false, false, false); f.Units.Items[11].MemberIds.Add(id); }
            f.Units.Items[11].MemberIds.Add(ObservationFixture.OwnMemberId);
            f.Units.Items[11].AttackTargets.Clear();
            var unit = Details(f.Call("game.inspect_entity", new { entityId = 11 })).GetProperty("unit");
            Check(f.Entities.ExistenceCheckCount <= 257, "Nested membership scanned more than 256 candidates plus its parent.");
            Check(unit.GetProperty("members").GetArrayLength() == 0, "The fixture's beyond-cap tail was unexpectedly scanned.");
            Check(unit.GetProperty("membersTruncated").GetBoolean(), "Unread membership tail was represented as a complete empty list.");
        });

        await Case("one combined observation shares its 4096 visibility budget across all detailed units", () =>
        {
            var f = new ObservationFixture();
            for (var n = 0; n < 50; n++)
            {
                var unitId = 5000 + n;
                f.Entities.Items[unitId] = new(unitId, true, true, true);
                var hidden = new List<int>();
                for (var j = 0; j < 100; j++) { var id = 100000 + n * 100 + j; f.Entities.Items[id] = new(id, false, false, false); hidden.Add(id); }
                f.Units.Items[unitId] = new() { MemberIds = hidden, AttachedMemberIds = hidden, AttackTargets = hidden };
            }
            var reply = f.Call("game.observe", new { owner = "local", limit = 200, includeDetails = true, includeMap = false });
            Check(f.Entities.ExistenceCheckCount <= 4096, "Per-unit scan limits multiplied into an unbounded whole-observation workload.");
            var units = reply.GetProperty("entities").EnumerateArray().Where(entity => entity.GetProperty("id").GetInt32() >= 5000)
                .Select(entity => entity.GetProperty("details").GetProperty("unit")).ToArray();
            Check(units.Any(unit => unit.GetProperty("membersTruncated").GetBoolean()), "Visibility budget exhaustion was hidden from the client.");
            Check(units.Any(unit => !unit.GetProperty("membersTruncated").GetBoolean()), "Complete early native lists should remain distinguishable from budget-limited ones.");
        });

        await Case("visible ID caching is per observation and duplicate references do not repeat damage reads", () =>
        {
            var f = new ObservationFixture();
            f.Units.Items[11].MemberIds = Enumerable.Repeat(ObservationFixture.OwnMemberId, 100).Append(21).ToList();
            var first = Details(f.Call("game.inspect_entity", new { entityId = 11 })).GetProperty("unit");
            Check(first.GetProperty("members").EnumerateArray().Select(id => id.GetInt32()).SequenceEqual(new[] { ObservationFixture.OwnMemberId, 21 }), "Duplicate native references were emitted repeatedly.");
            Check(first.GetProperty("memberDamageModels").GetArrayLength() == 2, "Duplicate references multiplied damage model reads.");
            Check(!first.GetProperty("membersTruncated").GetBoolean(), "A completely read deduplicated list was mislabeled truncated.");
            f.Entities.Items[21] = f.Entities.Items[21] with { Visible = false };
            var second = Details(f.Call("game.inspect_entity", new { entityId = 11 })).GetProperty("unit");
            Check(second.GetProperty("members").EnumerateArray().Select(id => id.GetInt32()).SequenceEqual(new[] { ObservationFixture.OwnMemberId }), "Previous-call visibility cache exposed an enemy after fog changed.");
        });

        await Case("null nested lists and buff entries isolate optional errors without inventing complete data", () =>
        {
            var f = new ObservationFixture();
            f.Units.Items[11].MemberIds = null!;
            f.Units.Items[11].AttachedMemberIds = null!;
            f.Units.Items[11].AttackTargets = null!;
            f.Buffs.Items[11] = new() { null! };
            var details = Details(f.Call("game.inspect_entity", new { entityId = 11 }));
            var unit = details.GetProperty("unit");
            foreach (var name in new[] { "members", "attachedMembers", "attackTargets" })
            {
                Check(unit.GetProperty(name).ValueKind == JsonValueKind.Null, "Unreadable nested list became false empty data: " + name);
                Check(unit.GetProperty(name + "Truncated").ValueKind == JsonValueKind.Null, "Unreadable list was assigned a definite truncation state: " + name);
                Check(Unavailable(details, "unit." + name), "Unreadable nested list missing its unavailable marker: " + name);
            }
            Check(details.GetProperty("buffs").ValueKind == JsonValueKind.Null && Unavailable(details, "buffs"), "Null native buff entry crashed or invented a complete list.");
            Check(details.GetProperty("damageModel").GetProperty("currentHealth").GetDouble() == 75, "Optional list failure discarded unrelated native health.");
        });

        await Case("production observations never inspect visible enemy or allied production actors", () =>
        {
            var f = new ObservationFixture();
            var system = f.Game.BattleView.ProductionSystemActor;
            foreach (var id in new[] { 21, 31 })
            {
                var producer = new NativeProducer { Progress = new[] { new NativeProductionProgress { ProductionIdentifier = "private_production_sentinel" } } };
                system.Producers[id] = producer;
                var reply = f.Call("game.inspect_entity", new { entityId = id });
                var details = Details(reply);
                Check(details.GetProperty("production").ValueKind == JsonValueKind.Null, "Non-owned production was exposed.");
                Check(details.GetProperty("productionScope").GetString() == "local-player-only", "Production observation scope was not explicit.");
                Check(!Unavailable(details, "production"), "Intentional privacy filtering was labeled a native failure.");
                Check(system.ProducerReads == 0 && producer.ProgressReads == 0, "Non-owned production actors were inspected before privacy filtering.");
                Check(!reply.ToString().Contains("private_production_sentinel", StringComparison.Ordinal), "Private production data appeared elsewhere in the observation.");
            }
        });

        await Case("owned production progress preserves native values and truncates active work at 64", () =>
        {
            var f = new ObservationFixture();
            var producer = new NativeProducer { Progress = Enumerable.Range(0, 65).Select(index => new NativeProductionProgress
                { ProductionIdentifier = "unit_" + index, ProductionTime = index == 0 ? float.NaN : 2.5f, ProductionProgressNormalized = index == 0 ? float.PositiveInfinity : 0 }).ToArray() };
            // An unreadable entry beyond the advertised cap must not be dereferenced.
            producer.Progress[64] = null!;
            f.Game.BattleView.ProductionSystemActor.Producers[11] = producer;
            var details = Details(f.Call("game.inspect_entity", new { entityId = 11 }));
            var production = details.GetProperty("production");
            var active = production.GetProperty("active");
            Check(production.GetProperty("hasProductionProgress").GetBoolean(), "Native production activity was lost.");
            Check(active.GetArrayLength() == 64 && production.GetProperty("truncated").GetBoolean(), "Production cap or truncation marker missing.");
            Check(active[0].GetProperty("identifier").GetString() == "unit_0", "Native production identifier changed.");
            Check(active[0].GetProperty("duration").ValueKind == JsonValueKind.Null && active[0].GetProperty("progressNormalized").ValueKind == JsonValueKind.Null, "Non-finite progress values should be null.");
            Check(active[1].GetProperty("duration").GetDouble() == 2.5 && active[1].GetProperty("progressNormalized").GetDouble() == 0, "Valid native duration or zero progress changed.");
            Check(producer.ProgressReads == 2 && !Unavailable(details, "production"), "Bounded active progress read failed or repeated unexpectedly.");
            Check(production.GetProperty("units").GetString()!.Contains("not the complete queued backlog", StringComparison.Ordinal), "Active work was presented as a full production queue.");
        });

        await Case("empty production and absent production actors remain distinct from failed reads", () =>
        {
            var f = new ObservationFixture();
            var absent = Details(f.Call("game.inspect_entity", new { entityId = 11 }));
            Check(absent.GetProperty("production").ValueKind == JsonValueKind.Null && !Unavailable(absent, "production"), "An inapplicable production actor became failed or fabricated data.");
            var producer = new NativeProducer();
            f.Game.BattleView.ProductionSystemActor.Producers[11] = producer;
            var empty = Details(f.Call("game.inspect_entity", new { entityId = 11 })).GetProperty("production");
            Check(!empty.GetProperty("hasProductionProgress").GetBoolean() && empty.GetProperty("active").GetArrayLength() == 0 && !empty.GetProperty("truncated").GetBoolean(), "Native empty production should be complete empty data.");
            foreach (var invalid in new NativeProductionProgress[][] { null!, new NativeProductionProgress[] { null! } })
            {
                producer.Progress = invalid;
                var failed = Details(f.Call("game.inspect_entity", new { entityId = 11 }));
                Check(failed.GetProperty("production").ValueKind == JsonValueKind.Null && Unavailable(failed, "production"), "Unreadable native progress was mistaken for an empty or partial queue.");
                Check(failed.GetProperty("damageModel").GetProperty("currentHealth").GetDouble() == 75, "Optional production failure discarded unrelated native health.");
            }
        });
    }
}
