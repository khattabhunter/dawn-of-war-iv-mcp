using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace DawnOfWarIV.McpBridge;

[BepInPlugin(Id, "Dawn of War IV MCP Bridge", "0.2.0")]
public sealed class Plugin : BasePlugin
{
    public const string Id = "io.github.khattabhunter.dow4mcp";
    private static Plugin? _instance;
    private readonly MainThreadQueue _queue = new();
    private readonly Harmony _harmony = new(Id);
    private PipeBridge? _bridge;
    private GameAdapter? _adapter;
    private long _lastFrameUtcTicks;
    private string? _bindingError;
    private string? _gameHash;
    private bool _controlBuildSupported;

    public override void Load()
    {
        _instance = this;
        try
        {
            using (var dll = File.OpenRead(Path.Combine(Paths.GameRootPath, "GameAssembly.dll")))
            using (var sha = SHA256.Create())
                _gameHash = Convert.ToHexString(sha.ComputeHash(dll)).ToLowerInvariant();
            _controlBuildSupported = _gameHash == "0106d97fe3c7739f14e26bcb5d4703ad03fabd4f81a66c43904f6bf9b6c25ce8";
            _adapter = new GameAdapter(Log.LogInfo, _controlBuildSupported);
            var update = _adapter.PumpType.GetMethod("Update", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null)
                ?? throw new MissingMethodException("TimeScaleManager.Update");
            _harmony.Patch(update, postfix: new HarmonyMethod(typeof(Plugin).GetMethod(nameof(Pump), BindingFlags.Static | BindingFlags.NonPublic)));
            Log.LogInfo("Game API signatures bound; waiting for the game update loop.");
        }
        catch (Exception ex)
        {
            _bindingError = ex.GetType().Name + ": " + ex.Message;
            Log.LogError("Game API binding failed. Only bridge diagnostics will be available. " + _bindingError);
        }
        _bridge = new PipeBridge(Dispatch, Log.LogInfo);
        _bridge.Start();
    }
    private static void Pump(object __instance)
    {
        var self = _instance;
        if (self == null) return;
        Interlocked.Exchange(ref self._lastFrameUtcTicks, DateTime.UtcNow.Ticks);
        try
        {
            self._adapter?.ObserveTimeManager(__instance);
            self._queue.Drain();
        }
        catch (Exception ex) { self.Log.LogError("MCP main-thread update failed: " + ex.GetType().Name); }
    }
    private Task<object> Dispatch(string method, JsonElement args, CancellationToken cancellation)
    {
        if (method == "bridge.status") return Task.FromResult<object>(new {
            version = "0.2.0-alpha.1", protocolVersion = 1, processId = Environment.ProcessId,
            bindingReady = _adapter != null && _bindingError == null,
            controlBuildSupported = _controlBuildSupported, gameAssemblySha256 = _gameHash,
            lastFrameAgeMs = FrameAge(), bindingError = _bindingError,
            game = "Warhammer 40,000: Dawn of War IV", transport = "current-user named pipe" });
        if (method == "bridge.capabilities") return Task.FromResult<object>(new {
            methods = _bindingError == null && _adapter != null ? _adapter.Methods : new[] { "bridge.status", "bridge.capabilities" },
            supportedOrderKinds = _controlBuildSupported ? (_adapter?.OrderKinds ?? Array.Empty<string>()) : Array.Empty<string>(),
            supportedActionKinds = _adapter?.ActionKinds ?? Array.Empty<string>(),
            actionBindingErrors = _adapter?.ActionBindingErrors,
            observationSchemaVersion = 1,
            offlineOnly = true, requiresMainThread = true, version = "0.2.0-alpha.1",
            limitations = new[] { "No campaign/menu automation or deterministic step/reset", "Orders and actions are queued native commands, not guaranteed completed actions", "Only local or currently visible entities are exposed", "Optional observation fields may be unavailable; inspect unavailableFields", "No built-in AI model, reward function, or autonomous strategy" } });
        if (_adapter == null || _bindingError != null) throw new BridgeException("UNSUPPORTED_BUILD", "Game API signatures could not be bound. Check bridge status.");
        if (!_adapter.Methods.Contains(method)) throw new BridgeException("NOT_SUPPORTED", "This game bridge does not support that method.");
        if (FrameAge() is null or > 5000) throw new BridgeException("GAME_NOT_UPDATING", "The main game update loop is not running. Return to the game and retry.");
        return _queue.EnqueueOperation(() => _adapter.CreateOperation(method, args), cancellation);
    }
    private double? FrameAge()
    {
        var last = Interlocked.Read(ref _lastFrameUtcTicks);
        return last == 0 ? null : TimeSpan.FromTicks(DateTime.UtcNow.Ticks - last).TotalMilliseconds;
    }
    public override bool Unload()
    {
        _bridge?.Dispose();
        _queue.Stop();
        _harmony.UnpatchSelf();
        _instance = null;
        return true;
    }
}
