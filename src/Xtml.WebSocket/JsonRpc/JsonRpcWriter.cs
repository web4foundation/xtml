namespace Xtml.WebSocket.JsonRpc;

internal ref partial struct JsonRpcWriter
{
    // TODO: Make this configurable?
    private const int COURTESY_FLUSH_THRESHOLD = 2 << 15; // 64k

    public static MessageBuilder Current(IFlusher flusher) => new(flusher, t_current ?? Batch.Get());
    public static MessageBuilder Current(IFlusher flusher, Batch batch) => new(flusher, batch);

    private static void CourtesyFlush(IFlusher flusher, Batch batch)
    {
        bool tooSlow = !flusher.IsFlushFresh;
        bool tooBig = batch.Length > COURTESY_FLUSH_THRESHOLD;
        if (tooSlow || tooBig || batch.IsImmediate)
        {
            // If interrupting a batch's scope, be sure to replace the stolen batch with a new one.
            t_current = batch.IsImmediate ? null : Batch.Get();
            flusher.FlushToWebSocket(batch);
        }
    }

    // Intentionally a ref struct so it cannot be used across an await boundary.
    internal ref struct FlushDisposable : IDisposable
    {
        private readonly IFlusher _flusher;

        public FlushDisposable(IFlusher flusher)
        {
            if (t_current is not null)
                throw new InvalidOperationException("A batch is already active on this thread.  This should be impossible");
            
            _flusher = flusher;
            t_current = Batch.Get();
        }

        public void Dispose()
        {
            var batch = t_current;
            ArgumentNullException.ThrowIfNull(batch);
            t_current = null;
            _flusher.FlushToWebSocket(batch);
        }
    }
}