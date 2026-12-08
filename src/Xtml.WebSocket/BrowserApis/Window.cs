using Xtml.BrowserApis;
using Xtml.WebSocket.JsonRpc;

namespace Xtml.WebSocket.BrowserApis;

internal partial class BrowserProxy : IWindow
{
    IWindow IWindow.Window => this;
    IConsole IWindow.Console => this;
    IDocument IWindow.Document => this;

    // TODO: I need a concept of undefined, because window.prompt(undefined, "the default") is different from window.prompt(null, "the default")

    void IWindow.Alert(string message) => JsonRpcWriter
        .Current(flusher)
        .Method("window.alert")
        .Param(message)
        .AsNotification();

    void IWindow.Focus() => JsonRpcWriter
        .Current(flusher)
        .Method("window.focus")
        .AsNotification();

    Task<string?> IWindow.Prompt(string? message, string? defaultValue) => JsonRpcWriter
        .Current(flusher)
        .Method("window.prompt")
        .Param(message)
        .OptionalParam(defaultValue)
        .AsRequest<string?>();
    
    // TODO: Move this to UI class once it actually exists.
    void IWindow.Invalidate() => throw new NotImplementedException();// bridge.Invalidate(); 
}
