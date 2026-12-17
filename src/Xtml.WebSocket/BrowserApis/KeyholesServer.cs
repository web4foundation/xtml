using Microsoft.Extensions.Logging;
using Xtml.BrowserApis;
using Xtml.Runtime;
using Xtml.Runtime.Utilities;
using Xtml.Templating;
using Xtml.WebSocket.JsonRpc;
using Xtml.WebSocket.Utilities;

namespace Xtml.WebSocket.BrowserApis;

internal struct KeyholesServer<T>(Bridge<T> bridge, ILogger logger)
    : IKeyholesServer where T : struct, IView
{
    private IConsole Console => bridge.Browser;
    private int? _requestId;

    public KeyholesServer<T> AsResponse(int id)
    {
        _requestId = id;
        return this;
    }

    public void DispatchEvent(Action listener)
    {
        try
        {
            using var _ = logger.LogStartingAndFinished("dispatchEvent");
            listener();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "An unexpected error in this event listener: {Message}", ex.Message);
            Console.Error(ex);
        }
    }

    public void DispatchEvent<TEvent>(Action<Event> listener, TEvent @event)
        where TEvent : struct, Event
    {
        try
        {
            using var _ = logger.LogStartingAndFinished("dispatchEvent");
            // TODO: Memory allocation casting from TEvent (struct) to Event interface.
            listener(@event);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "An unexpected error in this event listener: {Message}", ex.Message);
            Console.Error(ex);
        }
        finally
        {
            // Return buffer(s) to the pool
            @event.Dispose();
        }
    }

    public async Task DispatchEvent(Func<Task> listener)
    {
        try
        {
            using var _ = logger.LogStartingAndFinished("dispatchEvent");
            using var __ = bridge.FlushOnAwait();
            await listener();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "An unexpected error in this event listener: {Message}", ex.Message);
            Console.Error(ex);
        }
    }

    public async Task DispatchEvent<TEvent>(Func<Event, Task> listener, TEvent @event)
        where TEvent : struct, Event
    {
        try
        {
            using var _ = logger.LogStartingAndFinished("dispatchEvent");
            using var __ = bridge.FlushOnAwait();
            // TODO: Memory allocation casting from TEvent (struct) to Event interface.
            await listener(@event);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "An unexpected error in this event listener: {Message}", ex.Message);
            Console.Error(ex);
        }
        finally
        {
            // Return buffer(s) to the pool
            @event.Dispose();
        }
    }

    public void Ping()
    {
        using var _ = logger.LogStartingAndFinished("ping");

        if (_requestId is not int id)
        {
            logger.LogError("Cannot send ping response without a request ID.");
            return;
        }
        _requestId = null;

        JsonRpcWriter
            .Current(bridge)
            .Result("pong")
            .AsResponse(id);
    }

    public void Dump()
    {
        using var _ = logger.LogStartingAndFinished("dump");

        var buffer = bridge.CaptureSnapshot();
        new KeyholeDumper(Console, buffer).Dump();
    }

    public void Benchmark(int? threads)
    {
        using var _ = logger.LogStartingAndFinished("benchmark");

        // TODO: Implement
    }
}