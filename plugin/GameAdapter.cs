using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace DawnOfWarIV.McpBridge;

/// <summary>Explicit bindings to independently inspected native game APIs.</summary>
public sealed class GameAdapter
{
    private readonly Action<object> _log;
    private readonly Type _gameType, _entityType, _spatialType;
    private readonly MethodInfo _service;
    private readonly MethodInfo _select, _move, _attack, _attackMove, _halt;
    private readonly MethodInfo _ownEntities, _knownEntities;
    private readonly Type _selectMode, _vector2D;
    private readonly object _pauseCause;
    private readonly bool _allowControl;
    private object? _timeManager;
    private bool _ownsPause;
    private long _pauseGeneration;
    private long _sequence;
    private readonly Queue<object> _events = new();
    private long _oldestSequence = 1;
    public Type PumpType { get; }
    public string[] Methods => _allowControl
        ? new[] { "bridge.status", "bridge.capabilities", "game.state", "game.entities", "game.events", "game.order", "game.pause" }
        : new[] { "bridge.status", "bridge.capabilities", "game.state", "game.entities", "game.events" };
    public string[] OrderKinds => _allowControl ? new[] { "move", "attack_move", "attack", "stop" } : Array.Empty<string>();

    public GameAdapter(Action<object> log, bool allowControl = false)
    {
        _log = log;
        _allowControl = allowControl;
        _gameType = TypeIn("KingArt.GameLib.Public", "KingArt.GameLib.Game");
        _entityType = TypeIn("Dow4.Entities", "Assets.Code.Entities.EntityService");
        _spatialType = TypeIn("Dow4.Entities", "KingArt.Spatial.SpatialService");
        var locator = TypeIn("KingArt.GameCore.Public", "KingArt.GameCore.ServiceLocator");
        _service = locator.GetMethods(BindingFlags.Public | BindingFlags.Static).Single(m => m.Name == "GetService" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
        PumpType = TypeIn("Dow4.Gameplay.Standalone", "KingArt.TimeScale.TimeScaleManager");
        _select = _gameType.GetMethods().Single(m => m.Name == "Select" && m.GetParameters().Length == 3 && m.GetParameters()[1].ParameterType == typeof(int));
        _selectMode = _select.GetParameters()[0].ParameterType;
        _move = Method(_gameType, "Move", 4);
        _vector2D = _move.GetParameters()[0].ParameterType;
        _attackMove = Method(_gameType, "AttackMove", 2);
        _attack = _gameType.GetMethods().Single(m => m.Name == "Attack" && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(int));
        _halt = Method(_gameType, "Halt", 0);
        _ownEntities = Method(_entityType, "GetOwnEntities", 1);
        _knownEntities = Method(_entityType, "GetKnownEntities", 1);
        var pause = Method(PumpType, "Pause", 1);
        _pauseCause = Enum.Parse(pause.GetParameters()[0].ParameterType, "PauseFeature");
        // All data and mutation gates must exist before actions can be advertised.
        foreach (var name in new[] { "IsMultiplayerGame", "IsBattleRunning", "State", "LocalPlayerId", "LocalPlayerBattleSlotId", "BattleGeneration", "BattleView" }) RequireProperty(_gameType, name);
        foreach (var name in new[] { "DoesEntityStillExist", "IsOwner", "IsSelectable", "GetEntityIdentifier", "GetEntityType", "GetBattleSlotId" }) Method(_entityType, name, 1);
        Method(_spatialType, "GetFloorPosition", 1);
        Method(_entityType, "IsVisibleInFogOfWar", 1);
        Method(PumpType, "Resume", 1);
        RequireProperty(PumpType, "IsPaused");
        RequireProperty(PumpType, "CurrentCauses");
        if (_vector2D.GetConstructor(new[] { typeof(float), typeof(float) }) == null)
            throw new MissingMethodException("Vectrics.Vector2D(float,float)");
    }
    public void ObserveTimeManager(object manager)
    {
        _timeManager = manager;
        if (_ownsPause && !Boolean(Member(manager, "IsPaused"))) _ownsPause = false;
    }
    public object Execute(string method, JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object) throw new BridgeException("BAD_REQUEST", "params must be an object.");
        if (!Methods.Contains(method)) throw new BridgeException("NOT_SUPPORTED", "Control is unavailable for this game build or method.");
        try
        {
            return method switch {
                "game.state" => State(),
                "game.entities" => Entities(args),
                "game.events" => Events(args),
                "game.order" => Order(args),
                "game.pause" => Pause(args),
                _ => throw new BridgeException("NOT_SUPPORTED", "Unsupported game command.")
            };
        }
        catch (TargetInvocationException ex)
        {
            _log("Native game call failed: " + (ex.InnerException?.GetType().Name ?? ex.GetType().Name));
            throw new BridgeException("GAME_API_ERROR", "The native game API rejected the operation. No automatic retry was attempted.");
        }
    }
    private object Service(Type type) => _service.MakeGenericMethod(type).Invoke(null, null)
        ?? throw new BridgeException("NO_SESSION", "The requested game service is not available.");
    private object Game() => Service(_gameType);
    private static long Generation(object game) => Convert.ToInt64(Member(game, "BattleGeneration"), CultureInfo.InvariantCulture);
    private static bool IsLocalBattle(object game) => !Boolean(Member(game, "IsMultiplayerGame")) &&
        Boolean(Member(game, "IsBattleRunning")) && Member(game, "State")?.ToString() == "LocalPlaying";
    private static void RequireLocalBattle(object game, JsonElement? args = null)
    {
        if (!IsLocalBattle(game)) throw new BridgeException("OFFLINE_MATCH_REQUIRED", "Enter a running local offline battle. Multiplayer, replays, editor and menus are unsupported.");
        if (args is { } input && input.TryGetProperty("expectedBattleGeneration", out var expected))
        {
            if (expected.ValueKind != JsonValueKind.Number || !expected.TryGetInt64(out var value) || value < 0) throw new BridgeException("BAD_REQUEST", "expectedBattleGeneration must be a nonnegative integer.");
            if (value != Generation(game)) throw new BridgeException("STALE_BATTLE", "The battle changed after the snapshot; obtain fresh state before issuing another order.");
        }
        var view = Member(game, "BattleView") ?? throw new BridgeException("NO_BATTLE_VIEW", "Battle data is not ready.");
        if (!Boolean(Member(view, "SystemActorsReady")) || Boolean(Member(view, "GameFinished")))
            throw new BridgeException("BATTLE_NOT_READY", "Battle data is loading or the battle has ended.");
    }
    private object State()
    {
        var game = Game();
        var generation = Generation(game);
        var state = Member(game, "State")?.ToString() ?? "Unknown";
        if (!IsLocalBattle(game)) return new { available = false, gameState = state, isMultiplayer = Boolean(Member(game, "IsMultiplayerGame")), battleGeneration = generation,
            reason = "Detailed state is available only during a local offline battle." };
        RequireLocalBattle(game);
        var view = Member(game, "BattleView")!;
        var slot = Member(game, "LocalPlayerBattleSlotId")!;
        var resources = Member(view, "ResourceSystemActor")!;
        var getResource = Method(resources.GetType(), "GetResource", 2);
        var resourceType = getResource.GetParameters()[1].ParameterType;
        var balances = new Dictionary<string, object?>();
        foreach (var name in new[] { "Requisition", "Power", "Population", "Waaagh", "ResearchPoints", "Dominion", "CommandPoints", "VictoryPoints" })
        {
            if (!Enum.TryParse(resourceType, name, out var type)) continue;
            balances[name] = new {
                value = Finite(getResource.Invoke(resources, new[] { slot, type })),
                limit = Finite(Call(resources, "GetResourceLimit", slot, type)),
                netIncomePerSecond = Finite(Call(resources, "GetResourceNetIncomePerSecond", slot, type))
            };
        }
        return new {
            available = true, gameState = state, isMultiplayer = false, battleGeneration = generation,
            tick = Convert.ToInt32(Member(view, "CurrentTick")),
            localPlayerId = Convert.ToInt32(Member(game, "LocalPlayerId")),
            localPlayerSlot = Convert.ToInt32(slot), resources = balances,
            paused = _timeManager != null && Boolean(Member(_timeManager, "IsPaused")),
            pauseCauses = _timeManager == null ? null : Member(_timeManager, "CurrentCauses")?.ToString(),
            pauseOwnedByBridge = _ownsPause && _pauseGeneration == generation,
            eventSequence = _sequence, capturedAt = DateTimeOffset.UtcNow.ToString("O")
        };
    }
    private object Entities(JsonElement args)
    {
        var game = Game(); RequireLocalBattle(game);
        var owner = args.TryGetProperty("owner", out var o) ? (o.ValueKind == JsonValueKind.String ? o.GetString() : null) : "local";
        if (owner is not ("local" or "visible")) throw new BridgeException("BAD_REQUEST", "owner must be local or visible.");
        var limit = Integer(args, "limit", 100, 1, 200);
        var entityService = Service(_entityType); var spatial = Service(_spatialType);
        var spatialActors = Member(Member(game, "BattleView")!, "SpatialSystemActor")!;
        var getter = owner == "local" ? _ownEntities : _knownEntities;
        var filterType = getter.GetParameters()[0].ParameterType;
        // IL2CPP generic value types are generated as reference proxy classes.
        // Their native unboxing marshaler requires a non-null, zero-initialized
        // instance even though CoreCLR reports IsValueType=false.
        var filter = Activator.CreateInstance(filterType);
        if (!filterType.IsValueType && filter == null)
            throw new BridgeException("UNSUPPORTED_BUILD", "The entity filter proxy could not be created.");
        var list = getter.Invoke(entityService, new[] { filter });
        if (list == null) throw new BridgeException("NO_ENTITIES", "Entity service did not return a list.");
        var count = Convert.ToInt32(Member(list, "Count"));
        if (count is < 0 or > 100000) throw new BridgeException("INVALID_GAME_STATE", "Entity count is outside the supported range.");
        var output = new List<object>();
        var scanned = 0;
        for (; scanned < count && output.Count < limit; scanned++)
        {
            var id = Convert.ToInt32(Call(list, "get_Item", scanned));
            if (!Boolean(Call(entityService, "DoesEntityStillExist", id))) continue;
            var local = Boolean(Call(entityService, "IsOwner", id));
            var visible = local || Boolean(Call(entityService, "IsVisibleInFogOfWar", id));
            if (owner == "local" && !local || !visible) continue;
            var pos = Call(spatial, "GetFloorPosition", id)!;
            var hasSpatial = Method(spatialActors.GetType(), "HasSpatialModel", 2);
            var outType = hasSpatial.GetParameters()[1].ParameterType.GetElementType()!;
            var spatialArgs = new object?[] { id, Activator.CreateInstance(outType) };
            object? nativePosition = null;
            if (Boolean(hasSpatial.Invoke(spatialActors, spatialArgs)))
            {
                var actor = Call(spatialActors, "GetSpatialModelActor", spatialArgs[1]);
                if (actor != null)
                {
                    var native = Member(actor, "Position")!;
                    nativePosition = new { x = Finite(Member(native, "X")), y = Finite(Member(native, "Y")) };
                }
            }
            output.Add(new {
                id, identifier = Call(entityService, "GetEntityIdentifier", id)?.ToString(),
                type = Call(entityService, "GetEntityType", id)?.ToString(),
                ownerSlot = Convert.ToInt32(Call(entityService, "GetBattleSlotId", id)),
                isLocal = local, visible = true, selectable = Boolean(Call(entityService, "IsSelectable", id)),
                position = nativePosition,
                worldPosition = new { x = Finite(Member(pos, "x")), y = Finite(Member(pos, "y")), z = Finite(Member(pos, "z")) }
            });
        }
        return new { battleGeneration = Generation(game), owner, entities = output, truncated = scanned < count,
            tick = Convert.ToInt32(Member(Member(game, "BattleView")!, "CurrentTick")), capturedAt = DateTimeOffset.UtcNow.ToString("O") };
    }
    private object Order(JsonElement args)
    {
        var game = Game(); RequireLocalBattle(game, args);
        var kind = PipeBridge.RequiredString(args, "kind", 32);
        if (!OrderKinds.Contains(kind)) throw new BridgeException("NOT_SUPPORTED", "This order kind is not supported by this release.");
        if (!args.TryGetProperty("entityIds", out var idsValue) || idsValue.ValueKind != JsonValueKind.Array || idsValue.GetArrayLength() is < 1 or > 64)
            throw new BridgeException("BAD_REQUEST", "entityIds must contain 1 to 64 entities from a recent snapshot.");
        var ids = idsValue.EnumerateArray().Select(EntityId).Distinct().ToArray();
        var entityService = Service(_entityType);
        foreach (var id in ids)
        {
            if (!Boolean(Call(entityService, "DoesEntityStillExist", id)) || !Boolean(Call(entityService, "IsOwner", id)) || !Boolean(Call(entityService, "IsSelectable", id)))
                throw new BridgeException("INVALID_ENTITY", "Each commanded entity must exist, be selectable, and belong to the local player.");
        }
        object? position = null;
        var targetId = -1;
        if (kind is "move" or "attack_move")
        {
            if (!args.TryGetProperty("position", out var p) || p.ValueKind != JsonValueKind.Object)
                throw new BridgeException("BAD_REQUEST", "This order needs native map coordinates from entity.position.");
            if (p.TryGetProperty("z", out _)) throw new BridgeException("BAD_REQUEST", "Use native map {x,y} coordinates from entity.position, not worldPosition.");
            var x = Coordinate(p, "x"); var y = Coordinate(p, "y");
            position = Activator.CreateInstance(_vector2D, x, y);
        }
        if (kind == "attack")
        {
            if (!args.TryGetProperty("targetId", out var target)) throw new BridgeException("BAD_REQUEST", "Attack requires targetId.");
            targetId = EntityId(target);
            if (!Boolean(Call(entityService, "DoesEntityStillExist", targetId)) ||
                !Boolean(Call(entityService, "IsVisibleInFogOfWar", targetId)) ||
                Boolean(Call(entityService, "IsOwner", targetId)) || Boolean(Call(entityService, "IsAlly", targetId)))
                throw new BridgeException("INVALID_TARGET", "The attack target must be a currently visible hostile entity.");
        }
        var slot = Member(game, "LocalPlayerBattleSlotId")!;
        var beforeTick = Convert.ToInt32(Member(Member(game, "BattleView")!, "CurrentTick"));
        // The game queues selection and orders in sequence; use its normal command handler.
        _select.Invoke(game, new[] { Enum.Parse(_selectMode, "Clear"), (object)(-1), slot });
        _select.Invoke(game, new[] { Enum.Parse(_selectMode, "SetMainSelection"), (object)(-1), slot });
        foreach (var id in ids) _select.Invoke(game, new[] { Enum.Parse(_selectMode, "AddEntities"), (object)id, slot });
        switch (kind)
        {
            case "move": _move.Invoke(game, new[] { position, VectorZero(), (object)(-1), false }); break;
            case "attack_move": _attackMove.Invoke(game, new[] { position, (object)false }); break;
            case "attack": _attack.Invoke(game, new object[] { targetId, false }); break;
            case "stop": _halt.Invoke(game, null); break;
        }
        var result = new { status = "queued", kind, entityIds = ids, targetId = targetId < 0 ? (int?)null : targetId,
            battleGeneration = Generation(game), issuedAtTick = beforeTick,
            note = "Accepted by the native command facade. Check subsequent ticks and positions to confirm the gameplay effect. Unit selection now matches entityIds." };
        AddEvent("order_queued", result);
        return result;
    }
    private object VectorZero() => Activator.CreateInstance(_vector2D, 0f, 0f)!;
    private object Pause(JsonElement args)
    {
        var game = Game(); RequireLocalBattle(game, args);
        if (_timeManager == null) throw new BridgeException("GAME_NOT_UPDATING", "Time manager is not ready.");
        if (!args.TryGetProperty("paused", out var value) || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new BridgeException("BAD_REQUEST", "paused must be boolean.");
        var desired = value.GetBoolean(); var generation = Generation(game);
        var paused = Boolean(Member(_timeManager, "IsPaused"));
        if (_ownsPause && _pauseGeneration != generation) _ownsPause = false;
        if (desired && !paused)
        {
            if (Convert.ToInt32(Member(_timeManager, "CurrentCauses")) != 0)
                throw new BridgeException("PAUSE_CHANGED", "The game has an existing pause cause; leave it under player control.");
            Call(_timeManager, "Pause", _pauseCause);
            _ownsPause = Boolean(Member(_timeManager, "IsPaused")); _pauseGeneration = generation;
        }
        else if (!desired && paused)
        {
            if (!_ownsPause) throw new BridgeException("PAUSE_NOT_OWNED", "This pause was created by the game or the player. Resume it in the game.");
            if (Convert.ToInt32(Member(_timeManager, "CurrentCauses")) != Convert.ToInt32(_pauseCause))
                throw new BridgeException("PAUSE_CHANGED", "Other game pause causes are active. Resume through the game so they remain intact.");
            Call(_timeManager, "Resume", _pauseCause); _ownsPause = false;
        }
        var result = new { paused = Boolean(Member(_timeManager, "IsPaused")), requestedPaused = desired,
            pauseOwnedByBridge = _ownsPause, battleGeneration = generation };
        AddEvent("pause_changed", result);
        return result;
    }
    private void AddEvent(string type, object data)
    {
        var item = new { sequence = ++_sequence, type, timestamp = DateTimeOffset.UtcNow.ToString("O"), data };
        _events.Enqueue(item);
        while (_events.Count > 256) { _events.Dequeue(); _oldestSequence++; }
    }
    private object Events(JsonElement args)
    {
        long after = 0;
        if (args.TryGetProperty("afterSequence", out var a) && (a.ValueKind != JsonValueKind.Number || !a.TryGetInt64(out after)))
            throw new BridgeException("BAD_REQUEST", "afterSequence must be a nonnegative integer.");
        if (after < 0) throw new BridgeException("BAD_REQUEST", "afterSequence must be nonnegative.");
        var limit = Integer(args, "limit", 50, 1, 100);
        var skip = (int)Math.Clamp(after - _oldestSequence + 1, 0, _events.Count);
        return new { events = _events.Skip(skip).Take(limit).ToArray(), latestSequence = _sequence,
            oldestAvailableSequence = _oldestSequence, dropped = after < _oldestSequence - 1,
            scope = "Bridge-issued commands only; automatic combat/objective events are not implemented." };
    }
    private static Type TypeIn(string assembly, string fullName) => Assembly.Load(assembly).GetType(fullName, true)!;
    private static MethodInfo Method(Type type, string name, int arity) => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
        .Single(m => m.Name == name && m.GetParameters().Length == arity);
    private static void RequireProperty(Type type, string name)
    {
        if (type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) == null)
            throw new MissingMemberException(type.FullName, name);
    }
    private static object? Member(object obj, string name)
    {
        var t = obj.GetType();
        var p = t.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (p != null) return p.GetValue(obj);
        var f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (f != null) return f.GetValue(obj);
        throw new MissingMemberException(t.FullName, name);
    }
    private static object? Call(object instance, string method, params object?[] args) => Method(instance.GetType(), method, args.Length).Invoke(instance, args);
    private static bool Boolean(object? value) => value is bool b ? b : throw new BridgeException("INVALID_GAME_STATE", "A game boolean returned an unexpected type.");
    private static double? Finite(object? value)
    {
        if (value == null) return null;
        var d = Convert.ToDouble(value, CultureInfo.InvariantCulture); return double.IsFinite(d) ? d : null;
    }
    private static int Integer(JsonElement args, string key, int fallback, int min, int max)
    {
        if (!args.TryGetProperty(key, out var e)) return fallback;
        if (e.ValueKind != JsonValueKind.Number || !e.TryGetInt32(out var n) || n < min || n > max) throw new BridgeException("BAD_REQUEST", key + " is outside the supported range.");
        return n;
    }
    private static int EntityId(JsonElement e)
    {
        var valid = e.ValueKind == JsonValueKind.Number ? e.TryGetInt32(out var ignored) : false;
        int id;
        if (valid) id = e.GetInt32();
        else if (e.ValueKind == JsonValueKind.String && int.TryParse(e.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)) id = parsed;
        else throw new BridgeException("BAD_REQUEST", "Entity IDs must be signed 32-bit integers from a recent snapshot.");
        if (id < 0) throw new BridgeException("BAD_REQUEST", "Entity IDs cannot be negative.");
        return id;
    }
    private static float Coordinate(JsonElement p, string key)
    {
        if (!p.TryGetProperty(key, out var e) || e.ValueKind != JsonValueKind.Number || !e.TryGetSingle(out var v) || !float.IsFinite(v) || Math.Abs(v) > 100000)
            throw new BridgeException("BAD_REQUEST", "Position coordinates must be finite values within the supported map range.");
        return v;
    }
}
