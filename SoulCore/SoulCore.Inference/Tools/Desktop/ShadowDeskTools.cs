using System.Text.Json;
using SoulCore.Inference.Tooling;

namespace SoulCore.Inference.Tools.Desktop;

public sealed class ShadowScreenshotTool : ITool
{
    private static readonly JsonElement Parameters = JsonDocument.Parse(
        """{"type":"object","properties":{},"required":[]}""").RootElement.Clone();

    private readonly IComputerControlGate _gate;
    private readonly IShadowDeskClient _client;
    private readonly IDesktopViewHub? _view;

    public ShadowScreenshotTool(IComputerControlGate gate, IShadowDeskClient client, IDesktopViewHub? view = null)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _view = view;
    }

    public ToolDefinition Definition { get; } = new(
        Name: "shadow_screenshot",
        Description:
            "Capture the Shadow PC primary monitor (the Unreal Editor machine) as a JPEG. " +
            "Required before claiming you can see the editor. Later shadow_click coordinates are pixels in this image. " +
            "Requires AllowComputerControl and AllowDesktopCapture.",
        Parameters: Parameters);

    public async Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        if (!_gate.AllowComputerControl)
            return DesktopToolGate.RefuseControl(_gate);
        if (!_gate.AllowDesktopCapture)
            return DesktopToolGate.RefuseCapture();
        return await _client.ScreenshotAsync(_view, ct).ConfigureAwait(false);
    }
}

public sealed class ShadowListWindowsTool : ITool
{
    private static readonly JsonElement Parameters = JsonDocument.Parse(
        """{"type":"object","properties":{},"required":[]}""").RootElement.Clone();

    private readonly IComputerControlGate _gate;
    private readonly IShadowDeskClient _client;

    public ShadowListWindowsTool(IComputerControlGate gate, IShadowDeskClient client)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public ToolDefinition Definition { get; } = new(
        Name: "shadow_list_windows",
        Description:
            "List visible window titles and bounds on the Shadow PC. Titles and bounds only — not vision. " +
            "Requires AllowComputerControl.",
        Parameters: Parameters);

    public Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        if (!_gate.AllowComputerControl)
            return Task.FromResult(DesktopToolGate.RefuseControl(_gate));
        return _client.WindowsAsync(ct);
    }
}

public sealed class ShadowFocusWindowTool : ITool
{
    private static readonly JsonElement Parameters = JsonDocument.Parse(
        """
        {"type":"object","properties":{"title":{"type":"string","description":"Substring of an Unreal Editor window title. Empty focuses the first Unreal Editor window."}},"required":[]}
        """).RootElement.Clone();

    private readonly IComputerControlGate _gate;
    private readonly IShadowDeskClient _client;

    public ShadowFocusWindowTool(IComputerControlGate gate, IShadowDeskClient client)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public ToolDefinition Definition { get; } = new(
        Name: "shadow_focus_window",
        Description:
            "Bring an Unreal Editor window on the Shadow PC to the front. Only UnrealEditor windows can be focused. " +
            "Requires AllowComputerControl.",
        Parameters: Parameters);

    public Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        if (!_gate.AllowComputerControl)
            return Task.FromResult(DesktopToolGate.RefuseControl(_gate));
        return _client.FocusAsync(ShadowDeskToolArgs.ReadString(args, "title"), ct);
    }
}

public sealed class ShadowOpenEditorTool : ITool
{
    private static readonly JsonElement Parameters = JsonDocument.Parse(
        """{"type":"object","properties":{},"required":[]}""").RootElement.Clone();

    private readonly IComputerControlGate _gate;
    private readonly IShadowDeskClient _client;

    public ShadowOpenEditorTool(IComputerControlGate gate, IShadowDeskClient client)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public ToolDefinition Definition { get; } = new(
        Name: "shadow_open_editor",
        Description:
            "Launch Unreal Editor on the Shadow PC for the configured project, or report that it is already running. " +
            "Takes no path. Requires AllowComputerControl.",
        Parameters: Parameters);

    public Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        if (!_gate.AllowComputerControl)
            return Task.FromResult(DesktopToolGate.RefuseControl(_gate));
        return _client.OpenEditorAsync(ct);
    }
}

public sealed class ShadowClickTool : ITool
{
    private static readonly JsonElement Parameters = JsonDocument.Parse(
        """
        {"type":"object","properties":{"x":{"type":"integer"},"y":{"type":"integer"},"button":{"type":"string","description":"left, right, or middle"},"clicks":{"type":"integer","description":"1 or 2"}},"required":["x","y"]}
        """).RootElement.Clone();

    private readonly IComputerControlGate _gate;
    private readonly IShadowDeskClient _client;

    public ShadowClickTool(IComputerControlGate gate, IShadowDeskClient client)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public ToolDefinition Definition { get; } = new(
        Name: "shadow_click",
        Description:
            "Click the Shadow PC at pixels from the latest shadow_screenshot. " +
            "Refused unless Unreal Editor is the foreground window. Requires AllowComputerControl.",
        Parameters: Parameters);

    public Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        if (!_gate.AllowComputerControl)
            return Task.FromResult(DesktopToolGate.RefuseControl(_gate));
        if (!ShadowDeskToolArgs.TryPoint(args, "x", "y", out var x, out var y, out var error))
            return Task.FromResult(new ToolResult(false, error!, null));
        var button = ShadowDeskToolArgs.ReadString(args, "button") ?? "left";
        var clicks = ShadowDeskToolArgs.ReadInt(args, "clicks") ?? 1;
        return _client.ClickAsync(x, y, button, clicks, ct);
    }
}

public sealed class ShadowDragTool : ITool
{
    private static readonly JsonElement Parameters = JsonDocument.Parse(
        """
        {"type":"object","properties":{"x1":{"type":"integer"},"y1":{"type":"integer"},"x2":{"type":"integer"},"y2":{"type":"integer"},"button":{"type":"string"}},"required":["x1","y1","x2","y2"]}
        """).RootElement.Clone();

    private readonly IComputerControlGate _gate;
    private readonly IShadowDeskClient _client;

    public ShadowDragTool(IComputerControlGate gate, IShadowDeskClient client)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public ToolDefinition Definition { get; } = new(
        Name: "shadow_drag",
        Description:
            "Drag on the Shadow PC between two pixels from the latest shadow_screenshot. " +
            "Refused unless Unreal Editor is the foreground window. Requires AllowComputerControl.",
        Parameters: Parameters);

    public Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        if (!_gate.AllowComputerControl)
            return Task.FromResult(DesktopToolGate.RefuseControl(_gate));
        if (!ShadowDeskToolArgs.TryPoint(args, "x1", "y1", out var x1, out var y1, out var error)
            || !ShadowDeskToolArgs.TryPoint(args, "x2", "y2", out var x2, out var y2, out error))
        {
            return Task.FromResult(new ToolResult(false, error ?? "error: shadow_drag requires x1,y1,x2,y2.", null));
        }

        var button = ShadowDeskToolArgs.ReadString(args, "button") ?? "left";
        return _client.DragAsync(x1, y1, x2, y2, button, ct);
    }
}

public sealed class ShadowScrollTool : ITool
{
    private static readonly JsonElement Parameters = JsonDocument.Parse(
        """
        {"type":"object","properties":{"x":{"type":"integer"},"y":{"type":"integer"},"deltaY":{"type":"integer","description":"Positive scrolls up."},"deltaX":{"type":"integer"}},"required":["x","y","deltaY"]}
        """).RootElement.Clone();

    private readonly IComputerControlGate _gate;
    private readonly IShadowDeskClient _client;

    public ShadowScrollTool(IComputerControlGate gate, IShadowDeskClient client)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public ToolDefinition Definition { get; } = new(
        Name: "shadow_scroll",
        Description:
            "Scroll the Shadow PC at pixels from the latest shadow_screenshot. Positive deltaY scrolls up. " +
            "Refused unless Unreal Editor is the foreground window. Requires AllowComputerControl.",
        Parameters: Parameters);

    public Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        if (!_gate.AllowComputerControl)
            return Task.FromResult(DesktopToolGate.RefuseControl(_gate));
        if (!ShadowDeskToolArgs.TryPoint(args, "x", "y", out var x, out var y, out var error))
            return Task.FromResult(new ToolResult(false, error!, null));
        var deltaY = ShadowDeskToolArgs.ReadInt(args, "deltaY") ?? 0;
        var deltaX = ShadowDeskToolArgs.ReadInt(args, "deltaX") ?? 0;
        return _client.ScrollAsync(x, y, deltaY, deltaX, ct);
    }
}

public sealed class ShadowTypeTool : ITool
{
    private static readonly JsonElement Parameters = JsonDocument.Parse(
        """
        {"type":"object","properties":{"text":{"type":"string","description":"Text to type into the foreground Unreal Editor window. Max 2000 characters."}},"required":["text"]}
        """).RootElement.Clone();

    private readonly IComputerControlGate _gate;
    private readonly IShadowDeskClient _client;

    public ShadowTypeTool(IComputerControlGate gate, IShadowDeskClient client)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public ToolDefinition Definition { get; } = new(
        Name: "shadow_type",
        Description:
            "Type text into the foreground Unreal Editor window on the Shadow PC. " +
            "Requires AllowComputerControl.",
        Parameters: Parameters);

    public Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        if (!_gate.AllowComputerControl)
            return Task.FromResult(DesktopToolGate.RefuseControl(_gate));
        var text = ShadowDeskToolArgs.ReadString(args, "text");
        if (string.IsNullOrEmpty(text))
            return Task.FromResult(new ToolResult(false, "error: shadow_type requires 'text'.", null));
        return _client.TypeAsync(text, ct);
    }
}

public sealed class ShadowKeyTool : ITool
{
    private static readonly JsonElement Parameters = JsonDocument.Parse(
        """
        {"type":"object","properties":{"key":{"type":"string","description":"Key or chord: Enter, Escape, Tab, Ctrl+S, Alt+Tab."}},"required":["key"]}
        """).RootElement.Clone();

    private readonly IComputerControlGate _gate;
    private readonly IShadowDeskClient _client;

    public ShadowKeyTool(IComputerControlGate gate, IShadowDeskClient client)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public ToolDefinition Definition { get; } = new(
        Name: "shadow_key",
        Description:
            "Press a key or chord in the foreground Unreal Editor window on the Shadow PC. " +
            "Requires AllowComputerControl.",
        Parameters: Parameters);

    public Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        if (!_gate.AllowComputerControl)
            return Task.FromResult(DesktopToolGate.RefuseControl(_gate));
        var key = ShadowDeskToolArgs.ReadString(args, "key");
        if (string.IsNullOrWhiteSpace(key))
            return Task.FromResult(new ToolResult(false, "error: shadow_key requires 'key'.", null));
        return _client.KeyAsync(key, ct);
    }
}

internal static class ShadowDeskToolArgs
{
    public static string? ReadString(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var el))
            return null;
        return el.ValueKind == JsonValueKind.String ? el.GetString() : null;
    }

    public static int? ReadInt(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var el))
            return null;
        return el.TryGetInt32(out var value) ? value : null;
    }

    public static bool TryPoint(
        JsonElement args,
        string xName,
        string yName,
        out int x,
        out int y,
        out string? error)
    {
        x = 0;
        y = 0;
        var xv = ReadInt(args, xName);
        var yv = ReadInt(args, yName);
        if (xv is null || yv is null)
        {
            error = $"error: requires '{xName}' and '{yName}' (integers).";
            return false;
        }

        x = xv.Value;
        y = yv.Value;
        error = null;
        return true;
    }
}
