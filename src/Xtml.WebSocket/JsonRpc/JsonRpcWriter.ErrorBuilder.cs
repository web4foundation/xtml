namespace Xtml.WebSocket.JsonRpc;

internal ref partial struct JsonRpcWriter
{
    public ref partial struct ErrorBuilder(IFlusher flusher, Batch batch)
    {
        public ErrorBuilder Data(object data)
        {
            if (batch.Length == 0)
                batch.Utf8Json.WriteStartArray();

            throw new NotImplementedException();
        }

        public void AsNotification()
        {
            batch.Utf8Json.WriteEndObject();
            batch.Utf8Json.WriteEndObject();
            
            CourtesyFlush(flusher, batch);
        }
    }
}