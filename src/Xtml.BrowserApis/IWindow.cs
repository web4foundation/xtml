namespace Xtml.BrowserApis;

public interface IWindow
{
    IConsole Console { get; }
    IDocument Document { get; }
    IWindow Window { get; }

    void Focus();
    void Alert(string message);
    Task<string?> Prompt(string? message = null, string? defaultValue = null);

    // TODO: Move this to UI class once it actually exists.
    void Invalidate();
}
