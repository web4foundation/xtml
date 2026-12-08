namespace Xtml.WebSocket.JsonRpc;

internal interface IFlusher
{
    bool IsFlushFresh { get; }
    void FlushToWebSocket(JsonRpcWriter.Batch batch);
    Task<T> AwaitResult<T>(Guid id);
    IDisposable FlushOnAwait();
}
