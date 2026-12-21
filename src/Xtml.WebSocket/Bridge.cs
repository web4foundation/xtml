using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Xtml.Runtime;
using Xtml.Runtime.Composers;
using Xtml.Runtime.Utilities;
using Xtml.Templating;
using Xtml.WebSocket.BrowserApis;
using Xtml.WebSocket.Buffers;
using Xtml.WebSocket.JsonRpc;
using SystemWebSocket = System.Net.WebSockets.WebSocket;

namespace Xtml.WebSocket;

internal partial class Bridge<T> : IFlusher where T : struct, IView
{
    private readonly static ConcurrentDictionary<Guid, Bridge<T>> s_bridges = [];
    private readonly Func<Html> _template;
    private readonly ILogger _logger;
    private readonly Channel<JsonRpcMessageOrAsyncCallback> _eventLoopChannel;
    private readonly Channel<JsonRpcBatchAndSnapshot> _outputChannel;
    private readonly Stopwatch _lastFlush = Stopwatch.StartNew();
    private Keyhole[] _snapshot;
    private Dictionary<Guid, object>? _pendingRequests = null;
    private TimeSpan _refreshRate = TimeSpan.FromMilliseconds(1000d / 60d); // 60fps
    private bool _forceSequentialAsync = false;

    public Guid WindowId { get; init; }
    public BrowserProxy Browser { get; init; }
    public List<EventListener> RootEventListeners { get; init; }
    public bool IsFlushFresh => _lastFlush.Elapsed < _refreshRate;
    
    private record struct JsonRpcMessageOrAsyncCallback(
        ReadOnlySequence<byte>? Message,
        SendOrPostCallback? Callback,
        object? State
    );
    private record struct JsonRpcBatchAndSnapshot(
        JsonRpcWriter.Batch Batch,
        Keyhole[] Snapshot
    );

    private Bridge(Guid windowId, Func<Html> template, List<EventListener> listeners, ILogger logger)
    {
        WindowId = windowId;
        Browser = new BrowserProxy(this);
        _template = template;
        RootEventListeners = listeners;

        s_bridges[windowId] = this;
        _logger = logger;
        _snapshot = CaptureSnapshot(); // TODO: Should this be passed in as an arg from the byproduct of HtmlKeyComposer?

        _eventLoopChannel = Channel.CreateBounded<JsonRpcMessageOrAsyncCallback>(
            options: new(1000) // TODO: Make this limit configurable?
            {
                AllowSynchronousContinuations = true,
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = true,
                SingleWriter = false,
            },
            itemDropped: messageOrCallback =>
            {
                // TODO: Handle:
                // - Send error to the browser.
                // - Gracefully close WebSocket.
            }
        );

        _outputChannel = Channel.CreateBounded<JsonRpcBatchAndSnapshot>(
            options: new(1000) // TODO: Make this limit configurable?
            {
                AllowSynchronousContinuations = false, // Don't let network jitter impact the event loop.
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = true,
                SingleWriter = false,
            },
            itemDropped: output =>
            {
                // TODO: WebSocket is borked?  Handle:
                // - Skip the line and gracefully close it.
                // - Signal this bridge to unregister itself everywhere.
            }
        );
    }

    #if DEBUG
    static Bridge()
    {
        HotReload.UpdateApplicationEvent += updatedTypes =>
        {
            // TODO: This will switch to PubSub
        };
    }
    #endif

    public static async Task Bind(
        SystemWebSocket webSocket,
        Func<Html> template,
        List<EventListener> listeners,
        ILogger logger,
        CancellationToken shutdown)
    {
        // TODO: Remove WindowID entirely for this case?
        var windowId = Guid.NewGuid();
        var bridge = new Bridge<T>(windowId, template, listeners, logger);

        using var _ = RegisterShutdown(webSocket, shutdown);

        await Task.WhenAny(
            bridge.WebSocketRead(webSocket, CancellationToken.None),
            bridge.EventLoop(CancellationToken.None),
            bridge.WebSocketWrite(webSocket, CancellationToken.None)
        );

        logger.LogInformation("👋 Goodbye, {WindowId}!", windowId);

        s_bridges.Remove(windowId, out var _);
    }

    // public static async Task Bind(
    //     SystemWebSocket webSocket,
    //     Guid windowId,
    //     ILogger logger,
    //     CancellationToken shutdown)
    // {
    //     var bridge = new Bridge<T>(windowId, listeners: [], logger);

    //     using var _ = RegisterShutdown(webSocket, shutdown);

    //     await Task.WhenAny(
    //         bridge.WebSocketRead(webSocket, CancellationToken.None),
    //         bridge.EventLoop(CancellationToken.None),
    //         bridge.WebSocketWrite(webSocket, CancellationToken.None)
    //     );

    //     logger.LogInformation("👋 Goodbye, {WindowId}!", windowId);

    //     s_bridges.Remove(windowId, out var _);
    // }
    
    private async Task WebSocketRead(SystemWebSocket webSocket, CancellationToken cancel = default)
    {
        try
        {
            while (true)
            {
                var (result, message) = await webSocket.ReceiveAsync(cancel);
                if (result.MessageType == WebSocketMessageType.Close)
                    break;
                await _eventLoopChannel.Writer.WriteAsync(new(message, null, null), cancel);
            }
        }
        catch (WebSocketException wex)
        {
            _logger.LogInformation("WebSocketException: {Message}", wex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error occurred.");
        }
    }

    private async Task EventLoop(CancellationToken cancel = default)
    {
        while (await _eventLoopChannel.Reader.WaitToReadAsync(cancel))
        {
            using var _ = FlushOnDispose();
            while (_eventLoopChannel.Reader.TryRead(out var work))
            {
                if (work.Message is ReadOnlySequence<byte> message)
                {
                    ProcessMessage(message);
                }
                else if (work.Callback is SendOrPostCallback callback)
                {
                    using var __ = FlushOnAwait();
                    callback(work.State);
                }
            }
        }
    }

    private void ProcessMessage(ReadOnlySequence<byte> message)
    {
        bool shouldReturnToPool = true;
        try
        {
            var rpc = new JsonRpcReader(message);
            shouldReturnToPool = rpc switch
            {
                _ when rpc.Method.Length > 0
                    => ProcessRequestMessage(rpc, message),
                _ when rpc.Result.Length > 0 && rpc.IdAsGuid is Guid id
                    => ProcessResponseMessage(rpc, id),
                _ when rpc.Error.Length > 0
                    => ProcessErrorMessage(rpc),
                _ 
                    => throw new InvalidOperationException($"Unexpected message format: {Encoding.UTF8.GetString(message.ToArray())}")
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error handling JsonRpc message: {Message}", ex.Message);
        }
        finally
        {
            if (shouldReturnToPool)
                message.ReturnToPool();
        }
    }

    private bool ProcessRequestMessage(in JsonRpcReader rpc, ReadOnlySequence<byte> message)
    {
        var stateService = new StateService<T>(this, _logger);

        switch (rpc.Method)
        {
            case var method when method.SequenceEqual("keyholes.dump"u8):
                stateService.Dump();
                break;

            case var method when method.SequenceEqual("keyholes.benchmark"u8):
                stateService.Benchmark(
                    threads: rpc.Params.GetNextOptionalAsInt()
                );
                break;

            case var method when method.SequenceEqual("keyholes.ping"u8) && rpc.IdAsInt is int id:
                stateService
                    .AsResponse(id)
                    .Ping();
                break;

            case var method when method.EndsWith("dispatchEvent"u8):
                InvokeEventListener(
                    key: GetKey(method),
                    keyholes: stateService,
                    @event: rpc.Params.GetNextAsEvent(message, Browser)
                );
                return false; // @event will return the buffer(s) to the pool.

            default:
                _logger.LogError("Unrecognized method: {Method}.  This should be impossible and needs fixing.", Encoding.UTF8.GetString(rpc.Method));
                break;
        }

        return true;
    }

    private bool ProcessResponseMessage(in JsonRpcReader rpc, Guid id)
    {
        if (_pendingRequests?.TryGetValue(id, out var taskCompletionSource) ?? false)
        {
            _pendingRequests.Remove(id);
            var result = rpc.Result.ToArray(); // TODO: Allocates.  Use the SafeSpan?
            switch (taskCompletionSource)
            {
                case TaskCompletionSource<string?> tcs:
                    var isNull = result.SequenceEqual("null"u8);
                    tcs.SetResult(isNull
                        ? null
                        : Encoding.UTF8.GetString(result.AsSpan(1..^1))); // Strip surrounding quotes
                    break;
                case TaskCompletionSource<int> tcs:
                    tcs.SetResult(int.Parse(result));
                    break;
                case TaskCompletionSource<double> tcs:
                    tcs.SetResult(double.Parse(result));
                    break;
            }
        }
        else
        {
            _logger.LogError("No pending request found for result with ID: {Id}", id);
        }
        return true;
    }

    private bool ProcessErrorMessage(in JsonRpcReader rpc)
    {
        return true;
    }

    private void InvokeEventListener(ReadOnlySpan<byte> key, in StateService<T> keyholes, in LazyEvent @event)
    {
        // Do not handle this event if `stopPropagation()` or `stopImmediatePropagation()`
        // has previously been called on the browser's same event instance.
        if (Browser.IsPropagationStopped)
        {
            @event.Dispose();
            return;
        }

        switch (GetEventListener(key))
        {
            case { Action: { } withoutEvent }:
                @event.Dispose();                                   // Event not needed.  Return buffer to pool early.
                keyholes.DispatchEvent(withoutEvent);
                break;

            case { ActionEvent: { } withEvent }:
                keyholes.DispatchEvent(withEvent, @event);
                break;

            case { Func: { } withoutEventAsync }:
                @event.Dispose();                                   // Event not needed.  Return buffer to pool early.
                _ = keyholes.DispatchEvent(withoutEventAsync);      // Do not await here or it will block the event loop.
                break;

            case { FuncEvent: { } withEventAsync }:
                _ = keyholes.DispatchEvent(withEventAsync, @event); // Do not await here or it will block the event loop.
                break;

            default:
                @event.Dispose();
                _logger.LogWarning("Event listener not found.  Possible race condition.");
                break;
        }
    }

    private async Task WebSocketWrite(SystemWebSocket webSocket, CancellationToken cancel = default)
    {
        while (!cancel.IsCancellationRequested && webSocket.State == WebSocketState.Open)
        {
            try
            {
                var output = await _outputChannel.Reader.ReadAsync(cancel);

                if (output.Snapshot is { Length: > 0 } snapshot)
                {
                    Reconciler<MutationService<T>>.Diff(
                        mutator: new MutationService<T>(this, output.Batch), 
                        oldBuffer: _snapshot, 
                        newBuffer: snapshot
                    );
                    (_snapshot, snapshot) = (snapshot, _snapshot);
                    ArrayPool<Keyhole>.Shared.Return(snapshot);
                }

                if (output.Batch.GetOutputAndReset() is { Length: > 0 } buffer)
                {
                    await webSocket.SendAsync(buffer, cancel);
                    buffer.ReturnToPool();
                }
            }
            catch (OperationCanceledException ex)
            {
                _logger.LogInformation("HTTP request was aborted: {Message}", ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error writing to the WebSocket: {Message}", ex.Message);
            }
        }
    }

    public void FlushToWebSocket(JsonRpcWriter.Batch batch)
    {
        // Any thread can capture a snapshot and dirty-check it.
        // Reconciliation only runs from the output channel.
        var snapshot = CaptureSnapshot();
        if (!Reconciler<MutationService<T>>.IsDirty(_snapshot, snapshot))
        {
            ArrayPool<Keyhole>.Shared.Return(snapshot);
            snapshot = [];
        }

        if (snapshot.Length > 0 || batch.Length > 0)
            if (!_outputChannel.Writer.TryWrite(new(batch, snapshot)))
                throw new InvalidOperationException("Failed to write to output channel."); // TODO: How to fail?

        _lastFlush.Restart();
    }

    public void Invalidate()
    {
        if (_lastFlush.Elapsed > _refreshRate)
            FlushToWebSocket(JsonRpcWriter.Batch.Empty);
    }

    public Task<TResult> AwaitResult<TResult>(Guid id)
    {
        if (_pendingRequests?.Count >= 1000)
            throw new InvalidOperationException("Too many pending requests (1000).");

        var tcs = new TaskCompletionSource<TResult>();
        var pendingRequests = _pendingRequests ??= [];
        pendingRequests[id] = tcs;
        return tcs.Task;
    }

    private void PostToEventLoop(SendOrPostCallback callback, object? state)
    {
        if (!_eventLoopChannel.Writer.TryWrite(new(null, callback, state)))
            throw new InvalidOperationException("Failed to write to the event loop channel.");
    }

    private static ReadOnlySpan<byte> GetKey(ReadOnlySpan<byte> method)
    {
        var split = method.Split((byte)'\'');
        return split.MoveNext() && split.MoveNext()
            ? method[split.Current]
            : [];
    }

    private EventListener GetEventListener(ReadOnlySpan<byte> key)
    {
        using var perf = Perf.Measure("GetEventListener"); // TODO: Remove PerfCheck

        return key switch
        {
            // If the key starts with "win:" or "doc:" that means it's a top-level window or document event.
            // These live in a simple List<> and can be looked up by index.
            _ when key.StartsWith("win:"u8) || key.StartsWith("doc:"u8) =>
                int.TryParse(key[4..], out var index) && index < RootEventListeners.Count
                    ? RootEventListeners[index]
                    : default,
                    
            // Otherwise, it starts with "key" and is bound to some element buried somewhere in the HTML.
            // The only way to find it is to compose the HTML and compare every keyhole to the supplied key.
            _ => FindKeyComposer.Shared.FindEventListener(key, _template),
        };
    }

    public Keyhole[] CaptureSnapshot()
    {
        using var perf = Perf.Measure("CaptureSnapshot"); // TODO: Remove PerfCheck

        return SnapshotKeyComposer.Shared.Capture(_template);
    }

    private static CancellationTokenRegistration RegisterShutdown(SystemWebSocket webSocket, CancellationToken shutdown) =>
        shutdown.Register(static async state =>
        {
            if (state is SystemWebSocket webSocket)
                await webSocket.CloseAsync(
                    WebSocketCloseStatus.NormalClosure,
                    "Application ended...",
                    CancellationToken.None
                );
        }, webSocket);

    private JsonRpcWriter.FlushDisposable FlushOnDispose()
    {
        _lastFlush.Restart();
        return new(this);
    }

    public IDisposable FlushOnAwait()
    {
        // Allocation, but moot because async
        var syncCtx = new FlushBatchOrPostToEventLoopSynchronizationContext(this);
        SynchronizationContext.SetSynchronizationContext(syncCtx);
        return syncCtx;
    }

    private class FlushBatchOrPostToEventLoopSynchronizationContext(Bridge<T> bridge) : SynchronizationContext, IDisposable
    {
        private SynchronizationContext? _previous = SynchronizationContext.Current;
        private record struct StateHolder(
            SendOrPostCallback Callback, 
            object? State, 
            Bridge<T> Bridge, 
            FlushBatchOrPostToEventLoopSynchronizationContext SyncCtx
        );

        public override void Post(SendOrPostCallback callback, object? state)
        {
            ThreadPool.QueueUserWorkItem<StateHolder>(
                callBack: static stateHolder => {
                    var (callback, state, bridge, syncCtx) = stateHolder;

                    if (bridge._forceSequentialAsync)
                    {
                        bridge.PostToEventLoop(callback, state);
                    }
                    else
                    {
                        using var _ = bridge.FlushOnAwait();
                        using var __ = bridge.FlushOnDispose();
                        callback(state);
                    }
                },
                state: new StateHolder(callback, state, bridge, this),
                preferLocal: false
            );
        }

        public void Dispose() => SynchronizationContext.SetSynchronizationContext(_previous);
    }
}