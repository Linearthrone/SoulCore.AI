using SoulCore.Inference.Tooling;

namespace SoulCore.Inference.Tools.Desktop;

public interface IShadowDeskClient
{
    Task<ToolResult> ScreenshotAsync(IDesktopViewHub? view, CancellationToken ct = default);

    Task<ToolResult> WindowsAsync(CancellationToken ct = default);

    Task<ToolResult> FocusAsync(string? title, CancellationToken ct = default);

    Task<ToolResult> OpenEditorAsync(CancellationToken ct = default);

    Task<ToolResult> ClickAsync(int x, int y, string button, int clicks, CancellationToken ct = default);

    Task<ToolResult> DragAsync(int x1, int y1, int x2, int y2, string button, CancellationToken ct = default);

    Task<ToolResult> ScrollAsync(int x, int y, int deltaY, int deltaX, CancellationToken ct = default);

    Task<ToolResult> TypeAsync(string text, CancellationToken ct = default);

    Task<ToolResult> KeyAsync(string key, CancellationToken ct = default);
}
