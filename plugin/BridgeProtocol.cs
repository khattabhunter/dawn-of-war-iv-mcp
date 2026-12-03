using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DawnOfWarIV.McpBridge;

public sealed class BridgeException : Exception
{
    public string Code { get; }
    public BridgeException(string code, string message) : base(message) => Code = code;
}

/// <summary>A main-thread operation that may yield until a later game update.</summary>
public interface IMainThreadOperation
{
    bool TryExecute(CancellationToken cancellation, out object? result);
}

public sealed class ImmediateOperation : IMainThreadOperation
{
    private readonly Func<object> _execute;
    public ImmediateOperation(Func<object> execute) => _execute = execute;
    public bool TryExecute(CancellationToken cancellation, out object? result)
    {
        cancellation.ThrowIfCancellationRequested();
        result = _execute();
        return true;
    }
}

public sealed class MainThreadQueue
{
    private sealed record Work(Func<IMainThreadOperation> Begin, TaskCompletionSource<object> Completion,
        CancellationToken Cancellation, long Deadline)
    {
        public IMainThreadOperation? Operation { get; set; }
    }
    private readonly ConcurrentQueue<Work> _queue = new();
    private readonly object _gate = new();
    private Work? _active;
    private bool _stopped;
    private int _count;
    public Task<object> Enqueue(Func<object> execute, CancellationToken cancellation) =>
        EnqueueOperation(() => new ImmediateOperation(execute), cancellation);

    public Task<object> EnqueueOperation(Func<IMainThreadOperation> begin, CancellationToken cancellation)
    {
        lock (_gate)
        {
            if (_stopped) throw new BridgeException("STOPPED", "The game bridge stopped.");
            if (_count >= 32) throw new BridgeException("BUSY", "The game command queue is full.");
            var completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registration = cancellation.Register(() => completion.TrySetCanceled(cancellation));
            _ = completion.Task.ContinueWith(_ => registration.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            _queue.Enqueue(new Work(begin, completion, cancellation,
                Stopwatch.GetTimestamp() + Stopwatch.Frequency * 12));
            _count++;
            return completion.Task;
        }
    }
    public void Drain()
    {
        lock (_gate)
        {
            if (_stopped) return;
            for (var n = 0; n < 8; n++)
            {
                if (_active == null && !_queue.TryDequeue(out _active)) break;
                var work = _active!;
                if (work.Completion.Task.IsCompleted || work.Cancellation.IsCancellationRequested || Stopwatch.GetTimestamp() > work.Deadline)
                {
                    work.Completion.TrySetException(new BridgeException("EXPIRED", "Request expired before game execution completed."));
                    FinishActive();
                    continue;
                }
                try
                {
                    work.Operation ??= work.Begin();
                    // A pending operation owns the queue across updates. In particular,
                    // another order cannot replace its selection before native dispatch.
                    if (!work.Operation.TryExecute(work.Cancellation, out var result)) break;
                    work.Completion.TrySetResult(result!);
                }
                catch (Exception ex) { work.Completion.TrySetException(ex); }
                FinishActive();
            }
        }
    }
    private void FinishActive() { _active = null; _count--; }
    public void Stop()
    {
        lock (_gate)
        {
            _stopped = true;
            if (_active != null)
            {
                _active.Completion.TrySetException(new BridgeException("STOPPED", "The game bridge stopped."));
                FinishActive();
            }
            while (_queue.TryDequeue(out var work))
            {
                _count--;
                work.Completion.TrySetException(new BridgeException("STOPPED", "The game bridge stopped."));
            }
        }
    }
}

public sealed class PipeBridge : IDisposable
{
    public const int MaximumRequestBytes = 65_536;
    public const int MaximumResponseBytes = 4_194_304;
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<string, JsonElement, CancellationToken, Task<object>> _dispatch;
    private readonly Action<string> _log;
    private readonly string _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly string _pipe = $"dow4-mcp-{Environment.ProcessId}-{Guid.NewGuid():N}";
    private readonly string _discoveryPath;
    private readonly FileStream _instanceLock;
    private readonly object _cacheLock = new();
    private readonly object _lifecycleLock = new();
    private readonly Dictionary<string, (string Fingerprint, byte[] Response)> _responses = new();
    private readonly Queue<string> _responseOrder = new();
    private long _cachedBytes;
    private Task? _listener;

    public PipeBridge(Func<string, JsonElement, CancellationToken, Task<object>> dispatch, Action<string> log, string? discoveryDirectory = null)
    {
        _dispatch = dispatch; _log = log;
        var directory = discoveryDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DoW4Mcp");
        Directory.CreateDirectory(directory);
        _instanceLock = new FileStream(Path.Combine(directory, "bridge.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        _discoveryPath = Path.Combine(directory, "bridge.json");
    }
    public void Start()
    {
        // Publish the endpoint only after its listener is created.
        _listener = Task.Run(Listen);
    }
    private NamedPipeServerStream NewPipe() => new(_pipe, PipeDirection.InOut, 1,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
        MaximumRequestBytes, 65_536);
    private bool Publish()
    {
        lock (_lifecycleLock)
        {
        if (_stop.IsCancellationRequested) return false;
        var json = JsonSerializer.Serialize(new { protocolVersion = 1, processId = Environment.ProcessId,
            pipeName = @"\\.\pipe\" + _pipe, token = _token, startedAt = DateTimeOffset.UtcNow.ToString("O") });
        var temp = _discoveryPath + ".tmp-" + Environment.ProcessId;
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        File.Move(temp, _discoveryPath, true);
        return true;
        }
    }
    private async Task Listen()
    {
        await using var pipe = NewPipe();
        if (!Publish()) return;
        _log("Local MCP named-pipe bridge ready.");
        while (!_stop.IsCancellationRequested)
        {
            var connected = false;
            try
            {
                await pipe.WaitForConnectionAsync(_stop.Token);
                connected = true;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(14));
                await Handle(pipe, timeout.Token);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
            catch (OperationCanceledException) { /* Slow/disconnected local client: next connection. */ }
            catch (IOException) { /* A disconnect must not stop the listener. */ }
            catch (Exception ex) { _log("Bridge connection failed: " + ex.GetType().Name); }
            finally
            {
                if (connected)
                    try { pipe.Disconnect(); } catch (IOException) { }
            }
        }
    }
    private async Task Handle(Stream stream, CancellationToken cancellation)
    {
        string? id = null;
        byte[] response;
        try
        {
            var line = await ReadLine(stream, cancellation);
            using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 16 });
            var request = doc.RootElement;
            if (request.ValueKind != JsonValueKind.Object) throw new BridgeException("BAD_REQUEST", "Request must be an object.");
            id = RequiredString(request, "id", 128);
            var token = RequiredString(request, "token", 256);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(_token)))
                throw new BridgeException("UNAUTHORIZED", "Invalid bridge token.");
            if (!request.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var v) || v != 1)
                throw new BridgeException("PROTOCOL_VERSION", "Bridge protocol version 1 is required.");
            var method = RequiredString(request, "method", 64);
            if (!request.TryGetProperty("params", out var args) || args.ValueKind != JsonValueKind.Object)
                throw new BridgeException("BAD_REQUEST", "params must be an object.");
            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(method + "\n" + args.GetRawText())));
            response = null!;
            lock (_cacheLock)
            {
                if (_responses.TryGetValue(id, out var old))
                {
                    if (old.Fingerprint != fingerprint) throw new BridgeException("REQUEST_ID_REUSED", "A request id cannot be reused with different arguments.");
                    response = old.Response;
                }
            }
            if (response == null)
            {
                // Cache responses by request id. Clients must use a fresh id for each distinct call.
                using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                using var watch = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                var disconnect = WatchDisconnect(stream, operation, watch.Token);
                try
                {
                    var result = await _dispatch(method, args.Clone(), operation.Token).WaitAsync(operation.Token);
                    response = Serialize(new { version = 1, id, ok = true, result });
                    Remember(id, fingerprint, response);
                }
                finally
                {
                    watch.Cancel();
                    try { await disconnect; } catch (OperationCanceledException) { }
                }
            }
        }
        catch (BridgeException ex) { response = Error(id, ex.Code, ex.Message); }
        catch (JsonException) { response = Error(id, "BAD_JSON", "Malformed bridge JSON."); }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { response = Error(id, "GAME_ERROR", "The game API rejected this request. Inspect the local BepInEx log."); }
        await stream.WriteAsync(response, cancellation);
        await stream.WriteAsync(new byte[] { 10 }, cancellation);
        await stream.FlushAsync(cancellation);
        // FlushAsync only reaches the Windows pipe buffer. Disconnecting here can
        // discard its unread tail. Clients close after reading the complete JSONL
        // response; await that EOF under the connection timeout before recycling.
        var end = new byte[1];
        await stream.ReadAsync(end, cancellation);
    }
    private void Remember(string id, string fingerprint, byte[] response)
    {
        lock (_cacheLock)
        {
            _responses[id] = (fingerprint, response); _responseOrder.Enqueue(id); _cachedBytes += response.Length;
            while (_responseOrder.Count > 128 || _cachedBytes > 8 * 1024 * 1024)
            {
                var first = _responseOrder.Dequeue();
                if (_responses.Remove(first, out var entry)) _cachedBytes -= entry.Response.Length;
            }
        }
    }
    private static async Task WatchDisconnect(Stream stream, CancellationTokenSource operation, CancellationToken cancellation)
    {
        try
        {
            // One request per connection; EOF or additional input cancels unexecuted work.
            var extra = new byte[1];
            await stream.ReadAsync(extra, cancellation);
            operation.Cancel();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (IOException) { operation.Cancel(); }
    }
    public static string RequiredString(JsonElement obj, string key, int maximum)
    {
        if (!obj.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String)
            throw new BridgeException("BAD_REQUEST", key + " must be a string.");
        var text = value.GetString()!;
        if (text.Length is 0 || text.Length > maximum) throw new BridgeException("BAD_REQUEST", key + " has an invalid length.");
        return text;
    }
    public static async Task<byte[]> ReadLine(Stream stream, CancellationToken cancellation)
    {
        using var data = new MemoryStream();
        var buffer = new byte[1024];
        while (true)
        {
            var n = await stream.ReadAsync(buffer, cancellation);
            if (n == 0) throw new BridgeException("BAD_REQUEST", "Connection ended before the request newline.");
            var newline = Array.IndexOf(buffer, (byte)10, 0, n);
            var count = newline < 0 ? n : newline;
            if (data.Length + count > MaximumRequestBytes) throw new BridgeException("TOO_LARGE", "Bridge request exceeds 64 KiB.");
            data.Write(buffer, 0, count);
            if (newline >= 0)
            {
                if (newline != n - 1) throw new BridgeException("BAD_REQUEST", "Only one request is allowed per connection.");
                return data.ToArray();
            }
        }
    }
    private static byte[] Serialize(object response)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(response);
        if (data.Length >= MaximumResponseBytes) throw new BridgeException("TOO_LARGE", "Bridge response exceeds 4 MiB including newline; request fewer entities.");
        return data;
    }
    private static byte[] Error(string? id, string code, string message) => Serialize(new { version = 1, id, ok = false, error = new { code, message } });
    public void Dispose()
    {
        _stop.Cancel();
        lock (_lifecycleLock)
        {
        try
        {
            if (File.Exists(_discoveryPath))
            {
                using var d = JsonDocument.Parse(File.ReadAllText(_discoveryPath));
                if (d.RootElement.TryGetProperty("token", out var t) && t.GetString() == _token) File.Delete(_discoveryPath);
            }
        }
        catch (Exception) { /* Never remove another instance's endpoint. */ }
        _instanceLock.Dispose();
        }
    }
}
