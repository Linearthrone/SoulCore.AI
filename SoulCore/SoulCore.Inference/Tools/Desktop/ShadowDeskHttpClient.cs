using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SoulCore.Config;
using SoulCore.Inference.Tooling;

namespace SoulCore.Inference.Tools.Desktop;

public sealed class ShadowDeskHttpClient : IShadowDeskClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly TimeSpan ScreenshotTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _http;
    private readonly IOptions<ShadowDeskOptions> _options;
    private readonly ILogger<ShadowDeskHttpClient> _logger;

    public ShadowDeskHttpClient(
        HttpClient http,
        IOptions<ShadowDeskOptions> options,
        ILogger<ShadowDeskHttpClient> logger)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task<ToolResult> ScreenshotAsync(IDesktopViewHub? view, CancellationToken ct = default) =>
        SendAsync("/v1/screenshot", new { }, ScreenshotTimeout, ct, view);

    public Task<ToolResult> WindowsAsync(CancellationToken ct = default) =>
        SendAsync("/v1/windows", new { }, CallTimeout, ct, view: null);

    public Task<ToolResult> FocusAsync(string? title, CancellationToken ct = default) =>
        SendAsync("/v1/focus", new { title = title ?? "" }, CallTimeout, ct, view: null);

    public Task<ToolResult> OpenEditorAsync(CancellationToken ct = default) =>
        SendAsync("/v1/open-editor", new { }, CallTimeout, ct, view: null);

    public Task<ToolResult> ClickAsync(int x, int y, string button, int clicks, CancellationToken ct = default) =>
        SendAsync("/v1/click", new { x, y, button, clicks }, CallTimeout, ct, view: null);

    public Task<ToolResult> DragAsync(
        int x1, int y1, int x2, int y2, string button, CancellationToken ct = default) =>
        SendAsync("/v1/drag", new { x1, y1, x2, y2, button }, CallTimeout, ct, view: null);

    public Task<ToolResult> ScrollAsync(
        int x, int y, int deltaY, int deltaX, CancellationToken ct = default) =>
        SendAsync("/v1/scroll", new { x, y, deltaY, deltaX }, CallTimeout, ct, view: null);

    public Task<ToolResult> TypeAsync(string text, CancellationToken ct = default) =>
        SendAsync("/v1/type", new { text }, CallTimeout, ct, view: null);

    public Task<ToolResult> KeyAsync(string key, CancellationToken ct = default) =>
        SendAsync("/v1/key", new { key }, CallTimeout, ct, view: null);

    private async Task<ToolResult> SendAsync(
        string route,
        object body,
        TimeSpan timeout,
        CancellationToken ct,
        IDesktopViewHub? view)
    {
        var opts = _options.Value ?? new ShadowDeskOptions();
        var token = (opts.Token ?? "").Trim();
        if (token.Length == 0)
            return new ToolResult(false, ShadowDeskMessages.TokenNotConfigured, null);

        var baseUrl = string.IsNullOrWhiteSpace(opts.BaseUrl)
            ? ShadowDeskOptions.DefaultBaseUrl
            : opts.BaseUrl.Trim().TrimEnd('/');
        var url = baseUrl + route;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);

        string responseText;
        int status;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(body, options: JsonOptions)
            };
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);

            using var response = await _http.SendAsync(request, linked.Token).ConfigureAwait(false);
            status = (int)response.StatusCode;
            responseText = await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Shadow desk transport failure for {Route}", route);
            return new ToolResult(false, ShadowDeskMessages.Unavailable, new { route, reason = "transport" });
        }

        if (status == 401)
            return new ToolResult(false, ShadowDeskMessages.RejectedToken, new { route, reason = "unauthorized" });

        return Translate(route, status, responseText, view);
    }

    internal static ToolResult Translate(string route, int status, string responseText, IDesktopViewHub? view)
    {
        if (string.IsNullOrWhiteSpace(responseText))
        {
            return new ToolResult(
                false,
                ShadowDeskMessages.Unavailable,
                new { route, reason = "empty_body", status });
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(responseText);
        }
        catch (JsonException)
        {
            return new ToolResult(false, responseText.Trim(), new { route, reason = "non_json", status });
        }

        using (doc)
        {
            var root = doc.RootElement;
            var ok = root.TryGetProperty("ok", out var okEl)
                && okEl.ValueKind == JsonValueKind.True;

            if (!ok || status is < 200 or >= 300)
            {
                var error = ReadString(root, "error");
                return new ToolResult(
                    false,
                    string.IsNullOrWhiteSpace(error) ? ShadowDeskMessages.Unavailable : error,
                    root.Clone());
            }

            if (route.EndsWith("/screenshot", StringComparison.Ordinal))
                return TranslateScreenshot(root, view);

            if (route.EndsWith("/windows", StringComparison.Ordinal))
                return TranslateWindows(root);

            var message = ReadString(root, "message");
            if (string.IsNullOrWhiteSpace(message))
                message = "ok";
            return new ToolResult(true, message, root.Clone());
        }
    }

    private static ToolResult TranslateScreenshot(JsonElement root, IDesktopViewHub? view)
    {
        var width = ReadInt(root, "width");
        var height = ReadInt(root, "height");
        var screenWidth = ReadInt(root, "screenWidth");
        var screenHeight = ReadInt(root, "screenHeight");
        var b64 = ReadString(root, "jpegBase64") ?? "";
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(b64);
        }
        catch (FormatException)
        {
            return new ToolResult(false, ShadowDeskMessages.Unavailable, new { reason = "bad_jpeg" });
        }

        if (bytes.Length == 0)
            return new ToolResult(false, ShadowDeskMessages.Unavailable, new { reason = "empty_jpeg" });

        view?.RecordScreenshot(
            bytes,
            "jpeg",
            width,
            height,
            path: null,
            source: DesktopViewHub.SourceDesktop,
            action: "shadow_screenshot");

        var content =
            $"captured Shadow desktop {width}x{height} (screen {screenWidth}x{screenHeight}). " +
            "Click coordinates are pixels in this image.";
        return new ToolResult(true, content, new
        {
            bytes,
            format = "jpeg",
            width,
            height,
            screenWidth,
            screenHeight
        });
    }

    private static ToolResult TranslateWindows(JsonElement root)
    {
        if (!root.TryGetProperty("windows", out var windows) || windows.ValueKind != JsonValueKind.Array)
            return new ToolResult(true, "(no windows)", root.Clone());

        var lines = new List<string>();
        foreach (var window in windows.EnumerateArray())
        {
            var title = ReadString(window, "title") ?? "";
            var process = ReadString(window, "process") ?? "";
            lines.Add(
                $"{title} [{process}] x={ReadInt(window, "x")} y={ReadInt(window, "y")} " +
                $"w={ReadInt(window, "width")} h={ReadInt(window, "height")}");
        }

        var content = lines.Count == 0 ? "(no windows)" : string.Join("\n", lines);
        return new ToolResult(true, content, root.Clone());
    }

    private static string? ReadString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String)
            return null;
        return el.GetString();
    }

    private static int ReadInt(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var el))
            return 0;
        return el.TryGetInt32(out var value) ? value : 0;
    }
}
