using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace DawnOfWarIV.McpBridge;

/// <summary>Whitelisted, bounded observations; never enumerates hidden opponents or arbitrary fields.</summary>
public sealed partial class GameAdapter
{
    private static readonly string[] ObsResources = { "Requisition", "Power", "Population", "Waaagh", "ResearchPoints", "Dominion", "CommandPoints", "VictoryPoints" };
    private readonly Dictionary<int, bool> _obsVisibility = new();
    private readonly Dictionary<int, (object? Value, string[] Unavailable)> _obsDamage = new();
    private int _obsRemainingChecks;
    private void ObsBegin() { _obsVisibility.Clear(); _obsDamage.Clear(); _obsRemainingChecks = 4096; }

    private Dictionary<string, object?> ObsEnvelope(object game) => new()
    {
        ["schemaVersion"] = 1, ["source"] = "native", ["battleGeneration"] = Generation(game),
        ["tick"] = Convert.ToInt32(Member(Member(game, "BattleView")!, "CurrentTick")),
        ["capturedAt"] = DateTimeOffset.UtcNow.ToString("O"), ["perspective"] = "local-player",
        ["visibilityPolicy"] = "owned-or-currently-visible"
    };
    private bool ObsVisible(object service, int id)
    {
        if (_obsVisibility.TryGetValue(id, out var visible)) return visible;
        if (_obsRemainingChecks == 0) return false;
        _obsRemainingChecks--;
        visible = Boolean(Call(service, "DoesEntityStillExist", id)) &&
            (Boolean(Call(service, "IsOwner", id)) || Boolean(Call(service, "IsVisibleInFogOfWar", id)));
        _obsVisibility[id] = visible;
        return visible;
    }
    private static object ObsRequired(object? value) => value ?? throw new InvalidOperationException("Optional native observation is unavailable.");
    private static bool ObsBoolArg(JsonElement args, string name, bool fallback)
    {
        if (!args.TryGetProperty(name, out var value)) return fallback;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new BridgeException("BAD_REQUEST", name + " must be boolean.");
        return value.GetBoolean();
    }
    private static object? ObsOptional(string name, List<string> unavailable, Func<object?> get)
    {
        try { return get(); }
        catch (BridgeException ex) when (ex.Code == "INVALID_GAME_STATE") { unavailable.Add(name); return null; }
        catch (Exception ex) when (ex is MissingMemberException or TargetInvocationException or InvalidCastException or ArgumentException or InvalidOperationException or NotSupportedException or TypeLoadException or OverflowException)
        { unavailable.Add(name); return null; }
    }
    private static Dictionary<string, object?> ObsFields(object actor, List<string> unavailable, string prefix,
        string[] numbers, string[] booleans, string[]? labels = null)
    {
        var result = new Dictionary<string, object?>();
        foreach (var name in numbers) result[char.ToLowerInvariant(name[0]) + name[1..]] = ObsOptional(prefix + "." + name, unavailable, () => Finite(Member(actor, name)));
        foreach (var name in booleans) result[char.ToLowerInvariant(name[0]) + name[1..]] = ObsOptional(prefix + "." + name, unavailable, () => Boolean(Member(actor, name)));
        foreach (var name in labels ?? Array.Empty<string>()) result[char.ToLowerInvariant(name[0]) + name[1..]] = ObsOptional(prefix + "." + name, unavailable, () => ObsText(Member(actor, name)));
        return result;
    }
    private static string? ObsText(object? value)
    {
        var text = value?.ToString();
        return text == null ? null : text[..Math.Min(text.Length, 256)];
    }
    private static int ObsCount(object list)
    {
        ObsRequired(list);
        var count = list is Array array ? array.Length : Convert.ToInt32(
            list.GetType().GetProperty("Count") != null ? Member(list, "Count") : Member(list, "Length"));
        if (count is < 0 or > 100000) throw new InvalidOperationException("Native collection exceeds observation bound.");
        return count;
    }
    private static object ObsItem(object list, int index) => ObsRequired(list is Array array ? array.GetValue(index) : Call(list, "get_Item", index));
    private static object? ObsActor(object view, string system, string probe, string? getter, int id)
    {
        var actorSystem = ObsRequired(Member(view, system));
        var method = Method(actorSystem.GetType(), probe, 2);
        var outType = method.GetParameters()[1].ParameterType.GetElementType() ?? throw new InvalidOperationException("Expected actor output parameter.");
        var arguments = new object?[] { id, outType.IsValueType ? Activator.CreateInstance(outType) : null };
        if (!Boolean(method.Invoke(actorSystem, arguments))) return null;
        return getter == null ? arguments[1] : Call(actorSystem, getter, arguments[1]);
    }
    private static object? ObsPosition(object? value) => value == null ? null : new { x = Finite(Member(value, "X")), y = Finite(Member(value, "Y")) };

    private object InspectEntity(JsonElement args)
    {
        var game = Game(); RequireLocalBattle(game, args);
        ObsBegin();
        if (!args.TryGetProperty("entityId", out var input)) throw new BridgeException("BAD_REQUEST", "entityId is required.");
        var id = EntityId(input); var service = Service(_entityType);
        if (!ObsVisible(service, id)) throw new BridgeException("INVALID_ENTITY", "The entity must exist and be owned or currently visible.");
        var view = Member(game, "BattleView")!;
        var result = ObsEnvelope(game);
        result["entity"] = ObsEntity(view, service, id, true);
        return result;
    }
    private Dictionary<string, object?> ObsEntity(object view, object service, int id, bool includeDetails)
    {
        var unavailable = new List<string>();
        var result = new Dictionary<string, object?>
        {
            ["id"] = id, ["identifier"] = ObsText(Call(service, "GetEntityIdentifier", id)),
            ["type"] = ObsText(Call(service, "GetEntityType", id)), ["ownerSlot"] = Convert.ToInt32(Call(service, "GetBattleSlotId", id)),
            ["isLocal"] = Boolean(Call(service, "IsOwner", id)), ["visible"] = true,
            ["selectable"] = Boolean(Call(service, "IsSelectable", id))
        };
        result["position"] = ObsOptional("position", unavailable, () =>
        {
            var actor = ObsActor(view, "SpatialSystemActor", "HasSpatialModel", "GetSpatialModelActor", id);
            return actor == null ? null : ObsPosition(Member(actor, "Position"));
        });
        result["visionRange"] = ObsOptional("visionRange", unavailable, () => Finite(Call(service, "GetVisionRange", id)));
        if (includeDetails) result["details"] = ObsDetails(view, service, id);
        result["unavailableFields"] = unavailable;
        return result;
    }
    private Dictionary<string, object?> ObsDetails(object view, object service, int id)
    {
        var unavailable = new List<string>(); var result = new Dictionary<string, object?>();
        result["damageModel"] = ObsOptional("damageModel", unavailable, () => ObsDamage(view, id, unavailable));
        result["unit"] = ObsOptional("unit", unavailable, () =>
        {
            var actor = ObsActor(view, "UnitSystemActor", "IsUnit", "GetUnitActor", id);
            if (actor == null) return null;
            var unit = ObsFields(actor, unavailable, "unit", new[] { "MaxMemberCount", "ModelCount", "RangedCombatRange", "ActiveCombatRange", "ArmorPenetration", "DeployRatio" },
                new[] { "MayRetreat", "CanEnterStructure", "CanEnterCover", "IsBeingRepaired", "IsMarkedForDelayedDeath", "IsInReserve", "IsUncontrollable", "DeployActive" },
                new[] { "ActiveOrder", "ActiveState", "ActiveCombatStyle", "ActiveCombatStance" });
            foreach (var pair in new[] { (Key: "members", Native: "MemberIds"), (Key: "attachedMembers", Native: "AttachedMemberIds"), (Key: "attackTargets", Native: "AttackTargets") })
            {
                unit[pair.Key + "Truncated"] = null;
                unit[pair.Key] = ObsOptional("unit." + pair.Key, unavailable, () =>
                {
                    var ids = ObsVisibleIds(ObsRequired(Member(actor, pair.Native)), service, 64, out var truncated);
                    unit[pair.Key + "Truncated"] = truncated;
                    return ids;
                });
            }
            if (unit["members"] is int[] members)
                unit["memberDamageModels"] = members.Select(memberId => new { entityId = memberId,
                    damageModel = ObsOptional("unit.memberDamageModels." + memberId, unavailable, () => ObsDamage(view, memberId, unavailable)) }).ToArray();
            unit["memberLimit"] = 64;
            return unit;
        });
        result["structure"] = ObsOptional("structure", unavailable, () =>
        {
            var actor = ObsActor(view, "StructureSystemActor", "IsStructure", "GetStructureActor", id);
            if (actor == null) return null;
            return ObsFields(actor, unavailable, "structure", new[] { "ConstructionProgressNormalized", "MaxEnterableStructureOccupants", "EnterCooldownProgressNormalized" },
                new[] { "IsRepairable", "CanAutoConstruct", "ConstructionActive", "IsEnterableStructure", "IsEnterableStructureBlocked", "HasEnterableStructureOccupants", "CanRallyToEnterableStructure" }, new[] { "CurrentPhase" });
        });
        result["veterancy"] = ObsOptional("veterancy", unavailable, () =>
        {
            var actor = ObsActor(view, "VeterancySystemActor", "TryGetActor", null, id);
            return actor == null ? null : ObsFields(actor, unavailable, "veterancy", new[] { "CurrentLevel", "AccumulatedExperience", "MaxNextLevelExperience" }, new[] { "HasNextLevel" });
        });
        result["conquerable"] = ObsOptional("conquerable", unavailable, () => ObsConquerable(view, id, unavailable));
        result["resourceProduction"] = ObsOptional("resourceProduction", unavailable, () => ObsProduction(view, id));
        result["production"] = Boolean(Call(service, "IsOwner", id))
            ? ObsOptional("production", unavailable, () => ObsProductionProgress(view, id)) : null;
        result["productionScope"] = "local-player-only";
        result["buffs"] = ObsOptional("buffs", unavailable, () => ObsBuffs(view, id, unavailable));
        result["unavailableFields"] = unavailable;
        result["nullMeaning"] = "No applicable actor, non-finite native value, or unavailable field; binding/read failures are listed in unavailableFields. No values are estimated.";
        return result;
    }
    private int[] ObsVisibleIds(object list, object service, int limit, out bool truncated)
    {
        var result = new List<int>(); var seen = new HashSet<int>(); var count = ObsCount(list); var i = 0;
        for (; i < Math.Min(count, 256) && result.Count < limit; i++)
        {
            var id = Convert.ToInt32(ObsItem(list, i));
            if (id >= 0 && seen.Add(id) && ObsVisible(service, id)) result.Add(id);
        }
        truncated = i < count || _obsRemainingChecks == 0;
        return result.ToArray();
    }
    private object? ObsDamage(object view, int id, List<string> unavailable)
    {
        if (_obsDamage.TryGetValue(id, out var cached)) { unavailable.AddRange(cached.Unavailable); return cached.Value; }
        var actor = ObsActor(view, "CombatSystemActor", "HasDamageModel", "GetDamageModelActor", id);
        var failures = new List<string>();
        var value = actor == null ? null : ObsFields(actor, failures, "damageModel", new[] { "CurrentHealth", "MaxHealth", "CurrentHealthRatio", "CurrentArmourOfContempt", "MaxArmourOfContempt", "Armor", "DamageTaken", "InvulnerabilitySave" }, new[] { "Invulnerable" });
        _obsDamage[id] = (value, failures.ToArray()); unavailable.AddRange(failures); return value;
    }
    private static object? ObsConquerable(object view, int id, List<string> unavailable)
    {
        var actor = ObsActor(view, "ConquerSystemActor", "IsConquerable", "GetConquerableActor", id);
        return actor == null ? null : ObsFields(actor, unavailable, "conquerable", new[] { "Progress", "Range", "ProgressBattleSlotId" }, new[] { "IsOrderRequired", "IsBeingConquered" });
    }
    private static object? ObsProduction(object view, int id)
    {
        var actor = ObsActor(view, "ResourceSystemActor", "TryGetResourceProducer", null, id);
        if (actor == null) return null;
        var income = ObsRequired(Member(actor, "ResourceIncome"));
        var getter = Method(income.GetType(), "TryGetValue", 2); var resourceType = getter.GetParameters()[0].ParameterType;
        var values = new Dictionary<string, object?>();
        foreach (var name in ObsResources)
        {
            if (!Enum.TryParse(resourceType, name, out var type)) continue;
            var arguments = new object?[] { type, 0f };
            if (Boolean(getter.Invoke(income, arguments))) values[name] = Finite(arguments[1]);
        }
        return new { resourceIncome = values, grantsResourcesToAllies = Boolean(Member(actor, "GrantsResourcesToAllies")), units = "native ResourceIncome values" };
    }
    private static object? ObsProductionProgress(object view, int id)
    {
        var system = ObsRequired(Member(view, "ProductionSystemActor"));
        if (!Boolean(Call(system, "IsProducer", id))) return null;
        var actor = ObsRequired(Call(system, "GetProducerActor", id));
        var list = ObsRequired(Call(actor, "ActiveProductionProgress")); var count = ObsCount(list);
        var entries = new List<object>();
        for (var i = 0; i < Math.Min(count, 64); i++)
        {
            var progress = ObsItem(list, i);
            entries.Add(new { identifier = ObsText(Member(progress, "ProductionIdentifier")),
                duration = Finite(Member(progress, "ProductionTime")),
                progressNormalized = Finite(Member(progress, "ProductionProgressNormalized")) });
        }
        return new { hasProductionProgress = Boolean(Call(actor, "HasProductionProgress")), active = entries,
            truncated = count > 64, units = "Native production duration; progress is normalized. This is active work, not the complete queued backlog." };
    }
    private static object ObsBuffs(object view, int id, List<string> unavailable)
    {
        var option = ObsRequired(Call(ObsRequired(Member(view, "BuffSystemActor")), "GetBuffEntries", id));
        if (!Boolean(Member(option, "IsSome"))) return new { entries = Array.Empty<object>(), truncated = false };
        var list = ObsRequired(Call(option, "ValueOrError")); var count = ObsCount(list); var output = new List<object>();
        for (var i = 0; i < Math.Min(count, 64); i++)
        {
            var entry = ObsItem(list, i)!;
            // Buff display metadata, not private trigger internals or hidden affected entity identities.
            output.Add(new { identifier = ObsText(Member(entry, "BuffIdentifier")),
                localizationKey = ObsText(Member(entry, "LocaKey")), isVolatile = Boolean(Member(entry, "IsVolatile")),
                durationRatio = ObsOptional("buffs.durationRatio", unavailable, () =>
                {
                    var ratio = ObsRequired(Member(entry, "DurationRatio"));
                    return Boolean(Member(ratio, "IsSome")) ? Finite(Call(ratio, "ValueOrError")) : null;
                }) });
        }
        return new { entries = output, truncated = count > 64 };
    }
    private object Map(JsonElement args)
    {
        var game = Game(); RequireLocalBattle(game, args);
        ObsBegin();
        return ObsMap(game, Service(_entityType));
    }
    private Dictionary<string, object?> ObsMap(object game, object service)
    {
        var view = Member(game, "BattleView")!; var result = ObsEnvelope(game); var unavailable = new List<string>();
        var vertices = new List<Dictionary<string, double?>>();
        result["playableArea"] = ObsOptional("playableArea", unavailable, () =>
        {
            var polygon = ObsRequired(Call(ObsRequired(Member(view, "NavigationSystemActor")), "GetPlayableArea"));
            var count = ObsCount(polygon);
            if (count > 512) throw new InvalidOperationException("Polygon exceeds observation bound; do not return a false partial boundary.");
            for (var i = 0; i < count; i++)
            {
                var p = ObsItem(polygon, i)!;
                vertices.Add(new() { ["x"] = Finite(Member(p, "X")), ["y"] = Finite(Member(p, "Y")) });
            }
            return vertices;
        });
        result["bounds"] = result["playableArea"] != null && vertices.Count > 0 && vertices.All(p => p["x"] != null && p["y"] != null)
            ? new { minX = vertices.Min(p => p["x"]), maxX = vertices.Max(p => p["x"]), minY = vertices.Min(p => p["y"]), maxY = vertices.Max(p => p["y"]) } : null;
        var ids = ObsKnownIds(service, "visible", 4096, out var scanTruncated);
        var locations = new List<object>();
        foreach (var id in ids)
        {
            var resource = ObsOptional("locations.resourceProduction", unavailable, () => ObsProduction(view, id));
            var conquerable = ObsOptional("locations.conquerable", unavailable, () => ObsConquerable(view, id, unavailable));
            if (resource == null && conquerable == null) continue;
            if (locations.Count == 256) { scanTruncated = true; break; }
            var entity = ObsEntity(view, service, id, false); entity["resourceProduction"] = resource; entity["conquerable"] = conquerable;
            locations.Add(entity);
        }
        result["locations"] = locations; result["locationsTruncated"] = scanTruncated;
        result["coordinates"] = "Native Vectrics.Vector2D {x,y}, matching entity.position and command positions. Bounds do not imply pathability.";
        result["scope"] = "Static playable boundary and currently visible or owned resource/capture entities; no hidden resource locations, terrain grid, pathfinding or remembered fog data.";
        result["unavailableFields"] = unavailable.Distinct().ToArray();
        return result;
    }
    private int[] ObsKnownIds(object service, string owner, int limit, out bool truncated)
    {
        var getter = owner == "local" ? _ownEntities : _knownEntities;
        var list = getter.Invoke(service, new[] { Activator.CreateInstance(getter.GetParameters()[0].ParameterType) })!;
        var count = ObsCount(list); var ids = new List<int>(); var seen = new HashSet<int>(); var scanned = 0;
        for (; scanned < Math.Min(count, 4096) && ids.Count < limit; scanned++)
        {
            var id = Convert.ToInt32(ObsItem(list, scanned));
            if (seen.Add(id) && ObsVisible(service, id) && (owner != "local" || Boolean(Call(service, "IsOwner", id)))) ids.Add(id);
        }
        truncated = scanned < count || _obsRemainingChecks == 0; return ids.ToArray();
    }
    private object Observe(JsonElement args)
    {
        var game = Game(); RequireLocalBattle(game, args);
        ObsBegin();
        var owner = args.TryGetProperty("owner", out var input) && input.ValueKind == JsonValueKind.String ? input.GetString() : "local";
        if (owner is not ("local" or "visible") || (args.TryGetProperty("owner", out input) && input.ValueKind != JsonValueKind.String))
            throw new BridgeException("BAD_REQUEST", "owner must be local or visible.");
        var limit = Integer(args, "limit", 32, 1, 200);
        var details = ObsBoolArg(args, "includeDetails", true); var includeMap = ObsBoolArg(args, "includeMap", true);
        var service = Service(_entityType); var view = Member(game, "BattleView")!; var result = ObsEnvelope(game);
        var ids = ObsKnownIds(service, owner, limit, out var truncated);
        result["state"] = State(); result["owner"] = owner; result["entities"] = ids.Select(id => ObsEntity(view, service, id, details)).ToArray();
        result["truncated"] = truncated;
        if (includeMap) result["map"] = ObsMap(game, service);
        result["statistics"] = ObsStatistics(game);
        result["visibilityBudgetExhausted"] = _obsRemainingChecks == 0;
        result["atomic"] = true; result["atomicScope"] = "All fields read in one main-thread operation at the reported simulation tick; nulls and truncation still apply.";
        return result;
    }
    private static object ObsStatistics(object game)
    {
        var unavailable = new List<string>();
        var values = ObsOptional("localPlayerStatistics", unavailable, () =>
        {
            var system = ObsRequired(Member(Member(game, "BattleView")!, "StatisticSystemActor"));
            var method = Method(system.GetType(), "GetStatistic", 2); var type = method.GetParameters()[0].ParameterType;
            var result = new Dictionary<string, object?>(); var slot = Member(game, "LocalPlayerBattleSlotId");
            foreach (var name in new[] { "EntityProduced", "EntityLost", "EntityKilled", "ResourceEarn", "ResourceSpent", "DamageDealt", "ResearchCompleted", "StructuresDestroyed" })
                if (Enum.TryParse(type, name, out var kind)) result[name] = Finite(method.Invoke(system, new[] { kind, slot }));
            return result;
        });
        return new { localPlayer = values, unavailableFields = unavailable, semantics = "Raw native cumulative statistics, not a reward function." };
    }
}
