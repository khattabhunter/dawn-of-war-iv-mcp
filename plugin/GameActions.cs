using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace DawnOfWarIV.McpBridge;

public sealed partial class GameAdapter
{
    private readonly Dictionary<string, MethodInfo> _actionCommands = new(StringComparer.Ordinal);
    private readonly HashSet<string> _actionReaders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _actionBindingErrors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ActionHandle> _actionHandles = new(StringComparer.Ordinal);
    private readonly Queue<string> _actionHandleOrder = new();
    public bool CanReadActions => _actionReaders.Count != 0;
    public bool CanPerformActions => _allowControl && _actionCommands.Count != 0;
    public string[] ActionKinds => _actionReaders.OrderBy(x => x).ToArray();
    public IReadOnlyDictionary<string, string> ActionBindingErrors => _actionBindingErrors;

    // These optional bindings never disable the original bridge on older builds.
    private void InitializeActions()
    {
        var viewType = _gameType.GetProperty("BattleView")!.PropertyType;
        foreach (var spec in new[] {
            (Kind: "produce", Actor: "ProductionSystemActor", Method: "StartProduction", Arity: 3),
            (Kind: "research", Actor: "ResearchSystemActor", Method: "StartResearch", Arity: 3),
            (Kind: "upgrade", Actor: "UpgradeSystemActor", Method: "StartUpgrade", Arity: 4),
            (Kind: "construct", Actor: "ConstructionSystemActor", Method: "StartConstruction", Arity: 5),
            (Kind: "ability", Actor: "AbilitySystemActor", Method: "UseAbility", Arity: 7) })
        {
            try
            {
                var actorType = viewType.GetProperty(spec.Actor)?.PropertyType
                    ?? throw new MissingMemberException(viewType.FullName, spec.Actor);
                switch (spec.Kind)
                {
                    case "produce": Method(actorType, "IsProducer", 1); Method(actorType, "GetProducerActor", 1); break;
                    case "research": Method(actorType, "TryGetResearchOptionsActor", 2); break;
                    case "upgrade": Method(actorType, "TryGetUpgradeOptionsActor", 2); break;
                    case "construct": Method(actorType, "GetEntityConstructionOptions", 2); Method(actorType, "GetGlobalConstructionOptions", 2); break;
                    case "ability": Method(actorType, "GetAbilities", 2); break;
                }
                _actionReaders.Add(spec.Kind);
                var command = spec.Kind == "ability"
                    ? _gameType.GetMethods().Single(m => m.Name == "UseAbility" && m.GetParameters().Length == 7 &&
                        m.GetParameters()[1].ParameterType.FullName == "KingArt.BattleLib.Systems.AbilityId")
                    : Method(_gameType, spec.Method, spec.Arity);
                _actionCommands[spec.Kind] = command;
            }
            catch (Exception ex)
            {
                _actionBindingErrors[spec.Kind] = ex.GetType().Name;
                _log("Optional action binding unavailable: " + spec.Kind + " (" + ex.GetType().Name + ")");
            }
        }
    }

    private sealed record ActionHandle(int EntityId, string Key, string Identifier, long Generation,
        string? GameId, int PlayerId, int Slot, int ObservedTick, long Expires);
    private sealed class ActionCatalogLimit : Exception { }

    private sealed class NativeAction
    {
        public string Kind = "";
        public string Key = "";
        public string Identifier = "";
        public int NativeId;
        public int? UpgradeSlotId;
        public string? AbilityType;
        public string? TargetType;
        public string TargetMode = "none";
        public bool SupportsDirection;
        public bool RequiresSelection;
        public readonly List<string> Reasons = new();
        public readonly List<string> Unavailable = new();
        public readonly Dictionary<string, object?> Data = new(StringComparer.Ordinal);
        public bool Available => Reasons.Count == 0;
    }

    private object Actions(JsonElement args)
    {
        var game = Game(); RequireLocalBattle(game, args);
        if (!args.TryGetProperty("entityId", out var value) || value.ValueKind != JsonValueKind.Number)
            throw new BridgeException("BAD_REQUEST", "entityId must be a local entity ID from a fresh observation.");
        var entityId = EntityId(value);
        ActionRequireOwner(entityId);
        var limit = Integer(args, "limit", 64, 1, 256);
        var warnings = new List<object>();
        var candidates = ReadNativeActions(game, entityId, warnings);
        var view = Member(game, "BattleView")!;
        var tick = Convert.ToInt32(Member(view, "CurrentTick"));
        PruneActionHandles();
        var actions = new List<object>();
        foreach (var candidate in candidates.Take(limit))
        {
            var id = Guid.NewGuid().ToString("N");
            _actionHandles[id] = new ActionHandle(entityId, candidate.Key, candidate.Identifier, Generation(game),
                Member(game, "CurrentGameID")?.ToString(), Convert.ToInt32(Member(game, "LocalPlayerId")),
                Convert.ToInt32(Member(game, "LocalPlayerBattleSlotId")), tick,
                Stopwatch.GetTimestamp() + Stopwatch.Frequency * 30);
            _actionHandleOrder.Enqueue(id);
            var data = new Dictionary<string, object?>(candidate.Data) {
                ["actionId"] = id, ["entityId"] = entityId, ["kind"] = candidate.Kind,
                ["identifier"] = candidate.Identifier, ["nativeOptionId"] = candidate.Kind == "ability" ? null : candidate.NativeId,
                ["abilityId"] = candidate.Kind == "ability" ? candidate.NativeId : null,
                ["abilityType"] = candidate.AbilityType, ["upgradeSlotId"] = candidate.UpgradeSlotId,
                ["available"] = candidate.Available, ["blockedReasons"] = candidate.Reasons.Distinct().ToArray(),
                ["targetType"] = candidate.TargetType,
                ["targetRequirements"] = new { mode = candidate.TargetMode, directionSupported = candidate.SupportsDirection },
                ["requiresSelection"] = candidate.RequiresSelection,
                ["expiresInSeconds"] = 30, ["singleUse"] = true,
                ["unavailableFields"] = candidate.Unavailable.Distinct().ToArray()
            };
            actions.Add(data);
        }
        PruneActionHandles();
        return new { schemaVersion = 1, source = "native", battleGeneration = Generation(game), tick,
            capturedAt = DateTimeOffset.UtcNow.ToString("O"), perspective = "local-player",
            visibilityPolicy = "owned-or-currently-visible", entityId, actions,
            truncated = candidates.Count > limit || warnings.OfType<ActionCatalogWarning>().Any(w => w.reason == "native-options-truncated"), unavailableFields = warnings,
            note = "Costs, conditions and readiness are native observations. Handles expire after 30 seconds and are single-use; execution rechecks the option. Native gameplay still validates pathing, placement and detailed target rules." };
    }

    private sealed record ActionCatalogWarning(string category, string reason, string? errorType = null);
    private List<NativeAction> ReadNativeActions(object game, int entityId, List<object> warnings)
    {
        var result = new List<NativeAction>();
        var view = Member(game, "BattleView")!;
        foreach (var kind in _actionReaders.OrderBy(x => x))
        {
            if (result.Count >= 1024) { warnings.Add(new ActionCatalogWarning(kind, "native-options-truncated")); break; }
            var batch = new List<NativeAction>();
            var remaining = Math.Min(256, 1024 - result.Count);
            void CheckBudget() { if (batch.Count >= remaining) throw new ActionCatalogLimit(); }
            try
            {
                switch (kind)
                {
                    case "produce":
                        var production = Member(view, "ProductionSystemActor")!;
                        if (Boolean(Call(production, "IsProducer", entityId)))
                        {
                            var producer = Call(production, "GetProducerActor", entityId)!;
                            foreach (var option in ActionItems(Member(producer, "ProductionOptions"), 257, allowTruncation: true))
                            {
                                CheckBudget();
                                var action = EconomyAction(game, "produce", option, "ProductionOptionModelId", "BuildCost", "ConditionsActor");
                                action.Data["duration"] = ActionNumber(option, "BuildTime", action);
                                action.Data["durationUnit"] = "native-build-time";
                                batch.Add(action);
                            }
                        }
                        break;
                    case "research":
                        var research = ActionTryOut(Member(view, "ResearchSystemActor")!, "TryGetResearchOptionsActor", entityId);
                        if (research != null)
                            foreach (var option in ActionItems(Member(research, "ResearchOptions"), 257, allowTruncation: true))
                            {
                                CheckBudget();
                                var action = EconomyAction(game, "research", option, "ModelId", "BuildCost", "GlobalConditionsActor", "LocalConditionsActor");
                                ActionFlag(option, "Initialized", true, "not-initialized", action);
                                ActionFlag(option, "IsAvailable", true, "research-unavailable", action);
                                ActionFlag(option, "IsResearched", false, "already-researched", action);
                                ActionFlag(option, "IsOtherResearching", false, "already-researching", action);
                                action.Data["duration"] = ActionNumber(option, "Duration", action);
                                action.Data["durationUnit"] = "native-research-duration";
                                var queuePosition = ActionNumber(option, "QueuePosition", action);
                                action.Data["queuePosition"] = queuePosition;
                                // Native IsAvailable remains true while this building
                                // researches the option; the UI then offers cancellation.
                                // This endpoint only starts research, so it must not resubmit.
                                if (queuePosition == null) action.Reasons.Add("research-queue-state-unavailable");
                                else if (queuePosition >= 0) action.Reasons.Add("research-already-queued");
                                batch.Add(action);
                            }
                        break;
                    case "upgrade":
                        var upgrades = ActionTryOut(Member(view, "UpgradeSystemActor")!, "TryGetUpgradeOptionsActor", entityId);
                        if (upgrades != null)
                            foreach (var slot in ActionItems(Member(upgrades, "UpgradeSlots"), 64))
                                foreach (var option in ActionItems(Member(slot, "UpgradeOptions"), 257, allowTruncation: true))
                                {
                                    CheckBudget();
                                    var action = EconomyAction(game, "upgrade", option, "ModelId", "UpgradeCost", "ConditionsActor");
                                    action.UpgradeSlotId = Convert.ToInt32(Member(slot, "Id"));
                                    action.Key += ":" + action.UpgradeSlotId;
                                    ActionFlag(option, "Initialized", true, "not-initialized", action);
                                    ActionFlag(option, "Available", true, "upgrade-unavailable", action);
                                    var slotState = Member(slot, "SlotState")?.ToString();
                                    action.Data["slotState"] = slotState;
                                    action.Data["slottedUpgrade"] = Member(slot, "SlottedUpgrade")?.ToString();
                                    if (slotState != "Free") action.Reasons.Add("upgrade-slot-not-free");
                                    action.Data["nativeUnavailableReason"] = Member(option, "UnavailableReason")?.ToString();
                                    action.Data["duration"] = ActionNumber(option, "UpgradeTime", action);
                                    action.Data["durationUnit"] = "native-upgrade-time";
                                    batch.Add(action);
                                }
                        break;
                    case "construct":
                        var construction = Member(view, "ConstructionSystemActor")!;
                        if (!Boolean(Member(construction, "IsInitialized"))) break;
                        var options = ActionFillList(construction, "GetEntityConstructionOptions", entityId)
                            .Concat(ActionFillList(construction, "GetGlobalConstructionOptions", Member(game, "LocalPlayerBattleSlotId")!));
                        foreach (var option in options)
                        {
                            CheckBudget();
                            var action = EconomyAction(game, "construct", option, "ModelId", "BuildCost", "ConditionsActor");
                            ActionFlag(option, "Hidden", false, "hidden", action);
                            action.TargetMode = "position";
                            action.RequiresSelection = true;
                            action.Data["provider"] = Member(option, "Provider")?.ToString();
                            action.Data["orientation"] = "native-default-zero";
                            action.Data["placementValidated"] = false;
                            batch.Add(action);
                        }
                        break;
                    case "ability":
                        foreach (var actor in ActionFillList(Member(view, "AbilitySystemActor")!, "GetAbilities", entityId))
                        {
                            CheckBudget();
                            batch.Add(ReadAbilityAction(actor, entityId));
                        }
                        break;
                }
                result.AddRange(batch);
            }
            catch (ActionCatalogLimit)
            {
                result.AddRange(batch);
                warnings.Add(new ActionCatalogWarning(kind, "native-options-truncated"));
            }
            catch (Exception ex)
            {
                // A missing optional system does not erase the other native catalogs.
                warnings.Add(new ActionCatalogWarning(kind, "native-data-unavailable", ex.GetType().Name));
                _log("Native action catalog unavailable: " + kind + " (" + ex + ")");
            }
        }
        return result.GroupBy(x => x.Key, StringComparer.Ordinal).Select(x => x.First()).ToList();
    }

    private NativeAction EconomyAction(object game, string kind, object actor, string idMember, string costsMember, params string[] conditions)
    {
        var id = Convert.ToInt32(Member(actor, idMember));
        var action = new NativeAction { Kind = kind, Key = kind + ":" + id, NativeId = id,
            Identifier = Member(actor, "Identifier")?.ToString() ?? "" };
        var status = Member(actor, "Status")?.ToString();
        action.Data["status"] = status;
        action.Data["lockedReason"] = status == "Locked" ? Member(actor, "LockedReason")?.ToString() : null;
        if (status != "Visible") action.Reasons.Add("option-not-visible-or-unlocked");
        foreach (var name in conditions)
        {
            var condition = Member(actor, name);
            // The native production/research/construction/upgrade UI treats a
            // null optional conditions actor as no condition gate. Preserve the
            // absence in the observation rather than inventing an AllValid value.
            if (condition == null) { action.Data[name] = new { present = false, allValid = (bool?)null, conditions = Array.Empty<object>() }; continue; }
            if (!Boolean(Member(condition, "AllValid"))) action.Reasons.Add("conditions-not-met");
            action.Data[name] = new { allValid = Boolean(Member(condition, "AllValid")),
                conditions = ActionItems(Member(condition, "Conditions"), 128).Select(c => new {
                    valid = Boolean(Member(c, "IsValid")), enabled = Boolean(Member(c, "Enabled")),
                    tooltip = Member(c, "AdditionalTooltip")?.ToString() }).ToArray() };
        }
        var costs = Member(actor, costsMember);
        action.Data["costs"] = ReadActionCosts(costs);
        if (costs == null) { action.Unavailable.Add("costs"); action.Reasons.Add("costs-unavailable"); }
        else
        {
            var resourceActor = Member(Member(game, "BattleView")!, "ResourceSystemActor")!;
            var canPay = true;
            // Reconstruct summed resource entries through the game's own value type
            // and affordability method, including population/resource-limit rules.
            var nativeCosts = ActionItems(costs, 64).ToList();
            foreach (var group in nativeCosts.GroupBy(c => Convert.ToInt32(Member(c, "TypeOfResource"))))
            {
                var first = group.First();
                var total = group.Sum(c => Convert.ToDouble(Member(c, "Amount"), CultureInfo.InvariantCulture));
                if (!double.IsFinite(total) || total < 0 || total > float.MaxValue) { canPay = false; break; }
                var cost = Activator.CreateInstance(first.GetType(), Member(first, "TypeOfResource")!, (float)total)!;
                if (!Boolean(Call(resourceActor, "CanPayResource", Member(game, "LocalPlayerBattleSlotId"), cost))) canPay = false;
            }
            action.Data["canAfford"] = canPay;
            if (!canPay) action.Reasons.Add("insufficient-resources-or-capacity");
        }
        if (!_actionCommands.ContainsKey(kind)) action.Reasons.Add("native-command-unavailable");
        return action;
    }

    private NativeAction ReadAbilityAction(object actor, int entityId)
    {
        var kind = Member(actor, "AbilityType")?.ToString() ?? "";
        var id = Convert.ToInt32(Member(actor, "AbilityId"));
        var action = new NativeAction { Kind = "ability", Key = "ability:" + kind + ":" + id,
            NativeId = id, AbilityType = kind, Identifier = Member(actor, "Identifier")?.ToString() ?? "",
            TargetType = Member(actor, "TargetType")?.ToString(), RequiresSelection = true };
        if (Convert.ToInt32(Member(actor, "OwnerEntityId")) != entityId) action.Reasons.Add("ability-owner-mismatch");
        object? concrete = null;
        if (kind is "Aid" or "Buff" or "Charge" or "MultiStep" or "Retreat" or "TriggerWeapon")
        {
            try
            {
                var type = TypeIn("KingArt.BattleLib.Public", "KingArt.BattleLib.Actors." + kind + "AbilityActor");
                concrete = type.IsInstanceOfType(actor) ? actor : actor.GetType().GetMethods().Single(m =>
                    m.Name == "TryCast" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0)
                    .MakeGenericMethod(type).Invoke(actor, null);
            }
            catch (Exception) { action.Unavailable.Add("execution"); }
        }
        var execution = concrete == null ? null : Member(concrete, "Execution")?.ToString();
        action.Data["execution"] = execution;
        action.Data["passive"] = execution == null ? null : execution == "Passive";
        action.Data["triggerable"] = execution == "Active";
        if (execution != "Active") action.Reasons.Add(execution == null ? "execution-mode-unavailable" : "ability-not-active");
        var state = Member(actor, "State")?.ToString();
        action.Data["state"] = state;
        if (state != "ReadyToExecute") action.Reasons.Add("ability-not-ready");
        action.Data["visible"] = Boolean(Call(actor, "IsVisible"));
        if (!Boolean(Call(actor, "IsVisible"))) action.Reasons.Add("ability-not-visible");
        action.Data["enabled"] = Boolean(Call(actor, "IsEnabled"));
        if (!Boolean(Call(actor, "IsEnabled"))) action.Reasons.Add("ability-disabled");
        if (!Boolean(Member(actor, "ConditionsValid"))) action.Reasons.Add("conditions-not-met");
        action.Data["nativeDisableReason"] = Call(actor, "GetAbilityDisableReason")?.ToString();
        action.Data["nativeUnavailableReasons"] = ActionItems(Member(actor, "UnavailableReasons"), 128).Select(x => x.ToString()).ToArray();
        action.Data["autoExecuting"] = Boolean(Call(actor, "IsAutoExecuting"));
        action.Data["canAfford"] = Boolean(Member(actor, "CanAfford"));
        if (!Boolean(Member(actor, "CanAfford"))) action.Reasons.Add("insufficient-resources");
        action.Data["costs"] = ReadActionCosts(Member(actor, "ResourceCost"));
        action.Data["resourceCostPercent"] = ActionNumber(actor, "ResourceCostPercent", action);
        foreach (var name in new[] { "CurrentCooldown", "MaxCooldown", "CurrentCharges", "MaxCharges", "CurrentChargeRefillCooldown", "MaxChargeRefillCooldown", "ActiveProgress" })
            action.Data[char.ToLowerInvariant(name[0]) + name[1..]] = ActionNumber(actor, name, action);
        action.Data["nameLocalizationKey"] = Member(actor, "ToolTipLocaKeyName")?.ToString();
        action.Data["descriptionLocalizationKey"] = Member(actor, "ToolTipLocaKeyDescription")?.ToString();
        action.TargetMode = action.TargetType switch { "Self" => "none", "Free" => "position",
            "Enemy" or "Ally" or "OwnBattleSlot" or "AnyBattleSlot" => "entity", _ => "unsupported" };
        action.SupportsDirection = action.TargetMode == "position";
        if (action.TargetMode == "unsupported") action.Reasons.Add("unsupported-target-type");
        if (kind == "MultiStep" && concrete != null && !string.IsNullOrEmpty(Member(concrete, "StructureIdentifier")?.ToString()))
            action.Reasons.Add("ability-requires-structure-placement-input");
        if (kind == "Retreat" && concrete != null)
        {
            var eligibility = Call(concrete, "IsAbleToRetreat")?.ToString();
            action.Data["retreatEligibility"] = eligibility;
            if (eligibility != "True") action.Reasons.Add("cannot-retreat");
        }
        if (!_actionCommands.ContainsKey("ability")) action.Reasons.Add("native-command-unavailable");
        return action;
    }

    private static object? ReadActionCosts(object? costs) => costs == null ? null : ActionItems(costs, 64).Select(c => new {
        resource = Member(c, "TypeOfResource")?.ToString(), amount = Finite(Member(c, "Amount")) }).ToArray();
    private static double? ActionNumber(object obj, string name, NativeAction action)
    {
        try { return Finite(Member(obj, name)); }
        catch (MissingMemberException) { action.Unavailable.Add(name); return null; }
    }
    private static void ActionFlag(object obj, string name, bool desired, string reason, NativeAction action)
    {
        var value = Boolean(Member(obj, name));
        action.Data[char.ToLowerInvariant(name[0]) + name[1..]] = value;
        if (value != desired) action.Reasons.Add(reason);
    }

    private static object? ActionTryOut(object actor, string methodName, object input)
    {
        var method = Method(actor.GetType(), methodName, 2);
        var outType = method.GetParameters()[1].ParameterType.GetElementType()!;
        var args = new object?[] { input, outType.IsValueType ? Activator.CreateInstance(outType) : null };
        return Boolean(method.Invoke(actor, args)) ? args[1] : null;
    }
    private static List<object> ActionFillList(object actor, string methodName, object input)
    {
        var method = Method(actor.GetType(), methodName, 2);
        var list = Activator.CreateInstance(method.GetParameters()[1].ParameterType)!;
        method.Invoke(actor, new[] { input, list });
        return ActionItems(list, 257, allowTruncation: true).ToList();
    }
    private static IEnumerable<object> ActionItems(object? source, int cap, bool allowTruncation = false)
    {
        if (source == null) yield break;
        var type = source.GetType();
        object countSource = source;
        var countProperty = type.GetProperty("Count") ?? type.GetProperty("Length");
        var indexer = type.GetMethods().FirstOrDefault(m => m.Name == "get_Item" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(int));
        // IL2CPP interface wrappers do not inherit their native parent interfaces
        // as CLR interfaces. IReadOnlyList<T> exposes Item but Count lives on a
        // separately cast IReadOnlyCollection<T> wrapper.
        if (countProperty == null && type.IsGenericType &&
            type.GetGenericTypeDefinition().FullName == "Il2CppSystem.Collections.Generic.IReadOnlyList`1")
        {
            var collectionType = type.Assembly.GetType("Il2CppSystem.Collections.Generic.IReadOnlyCollection`1", true)!
                .MakeGenericType(type.GetGenericArguments());
            countSource = type.GetMethods().Single(m => m.Name == "TryCast" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0)
                .MakeGenericMethod(collectionType).Invoke(source, null)
                ?? throw new BridgeException("INVALID_GAME_STATE", "The native read-only collection could not be inspected.");
            countProperty = collectionType.GetProperty("Count");
        }
        if (countProperty != null && indexer != null)
        {
            var count = Convert.ToInt32(countProperty.GetValue(countSource));
            if (count < 0 || (!allowTruncation && count > cap)) throw new BridgeException("NATIVE_COLLECTION_LIMIT", "The native action collection exceeds the supported inspection limit.");
            for (var i = 0; i < Math.Min(count, cap); i++)
            {
                var item = indexer.Invoke(source, new object[] { i });
                if (item != null) yield return item;
            }
            yield break;
        }
        if (source is Array array)
        {
            if (!allowTruncation && array.Length > cap) throw new BridgeException("NATIVE_COLLECTION_LIMIT", "The native action collection exceeds the supported inspection limit.");
            for (var i = 0; i < Math.Min(array.Length, cap); i++) if (array.GetValue(i) is { } value) yield return value;
            yield break;
        }
        var enumerator = Call(source, "GetEnumerator")!;
        try
        {
            var seen = 0;
            while (Boolean(Call(enumerator, "MoveNext")))
            {
                if (seen++ >= cap)
                {
                    if (allowTruncation) yield break;
                    throw new BridgeException("NATIVE_COLLECTION_LIMIT", "The native action collection exceeds the supported inspection limit.");
                }
                if (Member(enumerator, "Current") is { } value) yield return value;
            }
        }
        finally
        {
            var dispose = enumerator.GetType().GetMethod("Dispose", Type.EmptyTypes);
            dispose?.Invoke(enumerator, null);
        }
    }

    private void ActionRequireOwner(int entityId)
    {
        var service = Service(_entityType);
        if (!Boolean(Call(service, "DoesEntityStillExist", entityId)) || !Boolean(Call(service, "IsOwner", entityId)))
            throw new BridgeException("INVALID_ENTITY", "Action discovery and execution require an existing local player's entity.");
    }
    private void PruneActionHandles()
    {
        var now = Stopwatch.GetTimestamp();
        while (_actionHandleOrder.TryPeek(out var id))
        {
            if (_actionHandles.TryGetValue(id, out var handle) && handle.Expires > now && _actionHandleOrder.Count <= 4096) break;
            _actionHandleOrder.Dequeue();
            _actionHandles.Remove(id);
        }
    }
    private IMainThreadOperation CreateActionOperation(JsonElement args) => new NativeActionOperation(this, args.Clone());

    private sealed class NativeActionOperation : IMainThreadOperation
    {
        private readonly GameAdapter _adapter;
        private readonly JsonElement _args;
        private ActionHandle? _handle;
        private string? _actionId;
        private int _selectionTick;
        private long _selectionDeadline;
        private bool _finished;
        public NativeActionOperation(GameAdapter adapter, JsonElement args) { _adapter = adapter; _args = args; }
        public bool TryExecute(CancellationToken cancellation, out object? result)
        {
            result = null;
            if (_finished) throw new InvalidOperationException("A native action cannot be dispatched twice.");
            try
            {
                cancellation.ThrowIfCancellationRequested();
                var game = _adapter.Game();
                _adapter.RequireOrderRunning(game);
                if (_handle == null)
                {
                    _actionId = PipeBridge.RequiredString(_args, "actionId", 32);
                    if (_actionId.Length != 32 || !_actionId.All(Uri.IsHexDigit)) throw new BridgeException("BAD_REQUEST", "actionId must be a handle returned by game.actions.");
                    if (!_args.TryGetProperty("expectedBattleGeneration", out var generation) || generation.ValueKind != JsonValueKind.Number || !generation.TryGetInt64(out var expected) || expected < 0)
                        throw new BridgeException("BAD_REQUEST", "expectedBattleGeneration is required for action execution.");
                    _adapter.PruneActionHandles();
                    if (!_adapter._actionHandles.TryGetValue(_actionId, out _handle)) throw new BridgeException("ACTION_EXPIRED", "This action handle expired, was used, or is unknown. Read game.actions again.");
                    if (expected != _handle.Generation) throw new BridgeException("STALE_BATTLE", "The handle belongs to another battle generation.");
                }
                _adapter.ValidateActionHandle(game, _handle);
                var action = _adapter.ReadNativeActions(game, _handle.EntityId, new List<object>()).SingleOrDefault(a => a.Key == _handle.Key && a.Identifier == _handle.Identifier)
                    ?? throw new BridgeException("ACTION_UNAVAILABLE", "The observed native option no longer exists.");
                if (!action.Available) throw new BridgeException("ACTION_UNAVAILABLE", "The native option is not ready: " + string.Join(", ", action.Reasons));
                var inputs = _adapter.ValidateActionInputs(game, _handle.EntityId, action, _args);
                if (action.RequiresSelection && _selectionDeadline == 0)
                {
                    _adapter._actionHandles.Remove(_actionId!); // Consume before any side effect; no automatic retries.
                    var slot = Member(game, "LocalPlayerBattleSlotId")!;
                    var view = Member(game, "BattleView")!;
                    if (Call(view, "GetSelectionActor", _handle.PlayerId) == null) throw new BridgeException("BATTLE_NOT_READY", "The local selection actor is not ready.");
                    _selectionTick = Convert.ToInt32(Member(view, "CurrentTick"));
                    foreach (var pair in new[] { (Mode: "Clear", Id: -1), (Mode: "SetMainSelection", Id: -1), (Mode: "AddEntities", Id: _handle.EntityId) })
                    {
                        cancellation.ThrowIfCancellationRequested();
                        _adapter._select.Invoke(game, new[] { Enum.Parse(_adapter._selectMode, pair.Mode), (object)pair.Id, slot });
                    }
                    _selectionDeadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 3;
                    return false;
                }
                if (action.RequiresSelection)
                {
                    if (Stopwatch.GetTimestamp() > _selectionDeadline) throw new BridgeException("SELECTION_NOT_APPLIED", "The requested selection was not confirmed. No gameplay action was sent; selection may have changed.");
                    var view = Member(game, "BattleView")!;
                    if (Convert.ToInt32(Member(view, "CurrentTick")) <= _selectionTick) return false;
                    var actor = Call(view, "GetSelectionActor", _handle.PlayerId);
                    if (actor == null) return false;
                    var ids = ActionItems(Member(actor, "SelectedEntities"), 65).Select(Convert.ToInt32).ToArray();
                    if (ids.Length != 1 || ids[0] != _handle.EntityId) return false;
                }
                _adapter._actionHandles.Remove(_actionId!);
                cancellation.ThrowIfCancellationRequested();
                _adapter.DispatchNativeAction(game, _handle.EntityId, action, inputs);
                _finished = true;
                result = new { status = "queued", actionId = _actionId, kind = action.Kind, entityId = _handle.EntityId,
                    identifier = action.Identifier, battleGeneration = Generation(game),
                    issuedAtTick = Convert.ToInt32(Member(Member(game, "BattleView")!, "CurrentTick")),
                    note = "Native availability and targeting were checked before dispatch. This confirms command submission; inspect subsequent state for production, placement or ability effects." };
                _adapter.AddEvent("action_queued", result);
                return true;
            }
            catch (TargetInvocationException ex)
            {
                _finished = true;
                _adapter._log("Native action failed: " + (ex.InnerException?.GetType().Name ?? ex.GetType().Name));
                throw new BridgeException("GAME_API_ERROR", "The native action call failed. No automatic retry was attempted.");
            }
            catch { _finished = true; throw; }
        }
    }

    private void ValidateActionHandle(object game, ActionHandle handle)
    {
        if (handle.Expires <= Stopwatch.GetTimestamp()) throw new BridgeException("ACTION_EXPIRED", "Read a fresh action catalog before executing this action.");
        if (Generation(game) != handle.Generation || Member(game, "CurrentGameID")?.ToString() != handle.GameId ||
            Convert.ToInt32(Member(game, "LocalPlayerId")) != handle.PlayerId || Convert.ToInt32(Member(game, "LocalPlayerBattleSlotId")) != handle.Slot)
            throw new BridgeException("STALE_BATTLE", "The battle or local player changed after this action was observed.");
        ActionRequireOwner(handle.EntityId);
    }
    private sealed record ActionInputs(int TargetId, object Position, object Direction);
    private ActionInputs ValidateActionInputs(object game, int entityId, NativeAction action, JsonElement args)
    {
        var hasPosition = args.TryGetProperty("position", out var p);
        var hasTarget = args.TryGetProperty("targetId", out var t);
        var hasDirection = args.TryGetProperty("direction", out var d);
        var targetId = -1;
        object position = VectorZero(), direction = VectorZero();
        if (action.TargetMode == "position")
        {
            if (!hasPosition || hasTarget || p.ValueKind != JsonValueKind.Object || p.TryGetProperty("z", out _))
                throw new BridgeException("BAD_TARGET", "This action requires native map position {x,y} and no targetId.");
            position = Activator.CreateInstance(_vector2D, Coordinate(p, "x"), Coordinate(p, "y"))!;
        }
        else if (action.TargetMode == "entity")
        {
            if (!hasTarget || hasPosition || t.ValueKind != JsonValueKind.Number) throw new BridgeException("BAD_TARGET", "This action requires a visible targetId and no position.");
            targetId = EntityId(t);
            var service = Service(_entityType);
            if (!Boolean(Call(service, "DoesEntityStillExist", targetId)))
                throw new BridgeException("INVALID_TARGET", "The target must exist and be owned or currently visible.");
            var own = Boolean(Call(service, "IsOwner", targetId));
            if (!own && !Boolean(Call(service, "IsVisibleInFogOfWar", targetId)))
                throw new BridgeException("INVALID_TARGET", "The target must exist and be owned or currently visible.");
            var ally = own || Boolean(Call(service, "IsAlly", targetId));
            if ((action.TargetType == "Enemy" && ally) || (action.TargetType == "Ally" && !ally) ||
                (action.TargetType == "OwnBattleSlot" && Convert.ToInt32(Call(service, "GetBattleSlotId", targetId)) != Convert.ToInt32(Member(game, "LocalPlayerBattleSlotId"))))
                throw new BridgeException("INVALID_TARGET", "The target does not meet the native ability relationship requirement.");
        }
        else if (action.TargetMode != "none" || hasPosition || hasTarget)
            throw new BridgeException("BAD_TARGET", "This action does not support the supplied target inputs.");
        if (hasDirection)
        {
            if (!action.SupportsDirection || !hasPosition || d.ValueKind != JsonValueKind.Object || d.TryGetProperty("z", out _))
                throw new BridgeException("BAD_TARGET", "Direction is supported only by the observed position-targeted ability.");
            var x = Coordinate(d, "x"); var y = Coordinate(d, "y");
            var length = Math.Sqrt((double)x * x + (double)y * y);
            direction = length == 0 ? VectorZero() : Activator.CreateInstance(_vector2D, (float)(x / length), (float)(y / length))!;
        }
        if (action.RequiresSelection && !Boolean(Call(Service(_entityType), "IsSelectable", entityId)))
            throw new BridgeException("INVALID_ENTITY", "The action's owning entity must remain selectable.");
        return new ActionInputs(targetId, position, direction);
    }
    private void DispatchNativeAction(object game, int entityId, NativeAction action, ActionInputs inputs)
    {
        if (!_actionCommands.TryGetValue(action.Kind, out var method)) throw new BridgeException("NOT_SUPPORTED", "The native action binding is unavailable.");
        var p = method.GetParameters();
        var slot = Member(game, "LocalPlayerBattleSlotId")!;
        object Id(int i) => Enum.ToObject(p[i].ParameterType, action.NativeId);
        object?[] args = action.Kind switch {
            "produce" or "research" => new[] { (object)entityId, slot, Id(2) },
            "upgrade" => new[] { (object)entityId, slot, Id(2), action.UpgradeSlotId!.Value },
            "construct" => new[] { slot, Id(1), inputs.Position, 0f, false },
            "ability" => new[] { Enum.Parse(p[0].ParameterType, action.AbilityType!), Id(1), inputs.TargetId, inputs.Position, inputs.Direction, false, false },
            _ => throw new BridgeException("NOT_SUPPORTED", "Unsupported native action kind.")
        };
        method.Invoke(game, args);
    }
}
