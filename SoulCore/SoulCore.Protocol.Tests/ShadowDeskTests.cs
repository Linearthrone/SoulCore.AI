using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SoulCore.Config;
using SoulCore.Inference.Tooling;
using SoulCore.Inference.Tools.Desktop;

namespace SoulCore.Protocol.Tests;

public class ShadowDeskTests
{
    [Fact]
    public void CoordMap_Fits4KTo1920LongEdge_AndMapsImagePoint()
    {
        var fitted = ShadowDeskCoordMap.Fit(3840, 2160);
        Assert.Equal((1920, 1080), fitted);

        var screen = ShadowDeskCoordMap.ToScreen(100, 100, 1920, 1080, 3840, 2160);
        Assert.Equal((200, 200), screen);
        Assert.False(ShadowDeskCoordMap.Inside(1920, 0, 1920, 1080));
        Assert.True(ShadowDeskCoordMap.Inside(1919, 1079, 1920, 1080));
    }

    [Theory]
    [InlineData("UnrealEditor.exe", true)]
    [InlineData("unrealeditor", true)]
    [InlineData("UnrealEditor-Cmd.exe", false)]
    [InlineData("CrashReportClientEditor.exe", false)]
    [InlineData("chrome.exe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void UnrealEditorProcess_OnlyInteractiveEditorPasses(string? name, bool expected)
    {
        Assert.Equal(expected, UnrealEditorProcess.IsEditor(name));
    }

    [Fact]
    public void WrongForeground_NamesTheWindow()
    {
        var text = UnrealEditorProcess.WrongForeground("Inbox - Gmail", "chrome.exe");
        Assert.Equal(
            "foreground is 'Inbox - Gmail' (chrome.exe), not Unreal Editor — focus the editor or call shadow_open_editor",
            text);
    }

    [Fact]
    public async Task HttpClient_SendsBearer_AndKeepsImagePixelsOnClick()
    {
        var handler = new StubHandler(_ => JsonOk("""{"ok":true,"message":"clicked"}"""));
        var client = Client(handler, token: new string('a', 32));

        var result = await client.ClickAsync(10, 20, "left", 1);

        Assert.True(result.Success);
        Assert.Equal("Bearer " + new string('a', 32), handler.LastAuthorization);
        Assert.EndsWith("/v1/click", handler.LastUrl, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(handler.LastBody);
        Assert.Equal(10, doc.RootElement.GetProperty("x").GetInt32());
        Assert.Equal(20, doc.RootElement.GetProperty("y").GetInt32());
    }

    [Fact]
    public async Task HttpClient_Unauthorized_UsesRejectedTokenSentence()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var client = Client(handler, token: new string('b', 32));

        var result = await client.WindowsAsync();

        Assert.False(result.Success);
        Assert.Equal(ShadowDeskMessages.RejectedToken, result.Content);
    }

    [Fact]
    public async Task HttpClient_TransportFailure_UsesUnavailableSentence()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("down"));
        var client = Client(handler, token: new string('c', 32));

        var result = await client.FocusAsync("Unreal");

        Assert.False(result.Success);
        Assert.Equal(ShadowDeskMessages.Unavailable, result.Content);
    }

    [Fact]
    public async Task HttpClient_MissingToken_DoesNotCall()
    {
        var handler = new StubHandler(_ => JsonOk("""{"ok":true}"""));
        var client = Client(handler, token: "  ");

        var result = await client.KeyAsync("Enter");

        Assert.False(result.Success);
        Assert.Equal(ShadowDeskMessages.TokenNotConfigured, result.Content);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task HttpClient_Screenshot_RecordsJpegOnTheViewHub()
    {
        var jpeg = Convert.ToBase64String(new byte[] { 1, 2, 3 });
        var body =
            $$"""{"ok":true,"width":1920,"height":1080,"screenWidth":3840,"screenHeight":2160,"format":"jpeg","jpegBase64":"{{jpeg}}"}""";
        var handler = new StubHandler(_ => JsonOk(body));
        var view = new RecordingView();
        var client = Client(handler, token: new string('d', 32));

        var result = await client.ScreenshotAsync(view);

        Assert.True(result.Success);
        Assert.Equal(new byte[] { 1, 2, 3 }, view.Bytes);
        Assert.Equal(1920, view.Width);
        Assert.Equal(1080, view.Height);
        Assert.Equal("jpeg", view.Format);
        Assert.Contains("1920x1080", result.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HttpClient_OpenEditor_SendsNoProjectPath()
    {
        var handler = new StubHandler(_ => JsonOk("""{"ok":true,"message":"launched Unreal Editor"}"""));
        var client = Client(handler, token: new string('e', 32));

        var result = await client.OpenEditorAsync();

        Assert.True(result.Success);
        Assert.EndsWith("/v1/open-editor", handler.LastUrl, StringComparison.Ordinal);
        Assert.DoesNotContain("uproject", handler.LastBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UnrealEditor.exe", handler.LastBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HttpClient_ForegroundRefusal_PassesAgentMessageThrough()
    {
        const string message =
            "foreground is 'Inbox' (chrome.exe), not Unreal Editor — focus the editor or call shadow_open_editor";
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { ok = false, error = message }),
                Encoding.UTF8,
                "application/json")
        });
        var client = Client(handler, token: new string('f', 32));

        var result = await client.TypeAsync("hello");

        Assert.False(result.Success);
        Assert.Equal(message, result.Content);
    }

    [Theory]
    [InlineData("click")]
    [InlineData("drag")]
    [InlineData("scroll")]
    [InlineData("type")]
    [InlineData("key")]
    [InlineData("windows")]
    [InlineData("focus")]
    [InlineData("open")]
    [InlineData("screenshot")]
    public async Task Tools_ControlGateClosed_DoNotCallTheAgent(string which)
    {
        var gate = new ComputerControlGate(allowDesktopCapture: true, allowComputerControl: false);
        var agent = new RecordingAgent();
        var tool = Tool(which, gate, agent);

        var result = await tool.ExecuteAsync(Args(which));

        Assert.False(result.Success);
        Assert.Equal(DesktopToolGate.ControlRequiresAuthorization, result.Content);
        Assert.Equal(0, agent.Calls);
    }

    [Fact]
    public async Task Screenshot_CaptureGateClosed_RefusesWithoutCalling()
    {
        var gate = new ComputerControlGate(allowDesktopCapture: false, allowComputerControl: true);
        var agent = new RecordingAgent();
        var tool = new ShadowScreenshotTool(gate, agent);

        var result = await tool.ExecuteAsync(JsonDocument.Parse("{}").RootElement);

        Assert.False(result.Success);
        Assert.Equal(DesktopToolGate.CaptureDisabled, result.Content);
        Assert.Equal(0, agent.Calls);
    }

    [Fact]
    public async Task OpenEditor_GateOpen_CallsClientWithNoExtraArgs()
    {
        var gate = new ComputerControlGate(allowDesktopCapture: true, allowComputerControl: true);
        var agent = new RecordingAgent();
        var tool = new ShadowOpenEditorTool(gate, agent);

        var result = await tool.ExecuteAsync(JsonDocument.Parse("{}").RootElement);

        Assert.True(result.Success);
        Assert.Equal(1, agent.OpenEditorCalls);
    }

    [Fact]
    public void Guidance_AddsShadowBlockOnce_EvenWhenComputerBlockAlreadyPresent()
    {
        var legacy = "hello\n\n" + ComputerUseGuidance.Block;
        var once = ComputerUseGuidance.AppendToPreamble(legacy);
        Assert.Contains(ComputerUseGuidance.ShadowMarker, once, StringComparison.Ordinal);
        Assert.Contains("shadow_screenshot", once, StringComparison.Ordinal);
        Assert.Contains("desktop_* stays on the Ubuntu guest", once, StringComparison.Ordinal);
        Assert.Equal(1, CountOf(once, ComputerUseGuidance.ShadowMarker));

        var twice = ComputerUseGuidance.AppendToPreamble(once);
        Assert.Equal(once, twice);
        Assert.Equal(1, CountOf(twice, ComputerUseGuidance.ShadowMarker));
    }

    [Fact]
    public void Guidance_FreshPreamble_ContainsShadowAndComputer()
    {
        var text = ComputerUseGuidance.AppendToPreamble("hello");
        Assert.Contains(ComputerUseGuidance.Marker, text, StringComparison.Ordinal);
        Assert.Contains(ComputerUseGuidance.ShadowMarker, text, StringComparison.Ordinal);
        Assert.Contains("shadow_screenshot", text, StringComparison.Ordinal);
        Assert.Equal(text, ComputerUseGuidance.AppendToPreamble(text));
    }

    private static int CountOf(string text, string token)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += token.Length;
        }

        return count;
    }

    private static ShadowDeskHttpClient Client(StubHandler handler, string token)
    {
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        var options = Options.Create(new ShadowDeskOptions
        {
            BaseUrl = "http://shadow.test:8091",
            Token = token
        });
        return new ShadowDeskHttpClient(http, options, NullLogger<ShadowDeskHttpClient>.Instance);
    }

    private static ITool Tool(string which, ComputerControlGate gate, RecordingAgent agent) => which switch
    {
        "click" => new ShadowClickTool(gate, agent),
        "drag" => new ShadowDragTool(gate, agent),
        "scroll" => new ShadowScrollTool(gate, agent),
        "type" => new ShadowTypeTool(gate, agent),
        "key" => new ShadowKeyTool(gate, agent),
        "windows" => new ShadowListWindowsTool(gate, agent),
        "focus" => new ShadowFocusWindowTool(gate, agent),
        "open" => new ShadowOpenEditorTool(gate, agent),
        "screenshot" => new ShadowScreenshotTool(gate, agent),
        _ => throw new ArgumentOutOfRangeException(nameof(which), which, null)
    };

    private static JsonElement Args(string which) => which switch
    {
        "click" => JsonDocument.Parse("""{"x":1,"y":2}""").RootElement,
        "drag" => JsonDocument.Parse("""{"x1":1,"y1":2,"x2":3,"y2":4}""").RootElement,
        "scroll" => JsonDocument.Parse("""{"x":1,"y":2,"deltaY":-120}""").RootElement,
        "type" => JsonDocument.Parse("""{"text":"hi"}""").RootElement,
        "key" => JsonDocument.Parse("""{"key":"Enter"}""").RootElement,
        _ => JsonDocument.Parse("{}").RootElement
    };

    private static HttpResponseMessage JsonOk(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        public int Calls { get; private set; }
        public string LastUrl { get; private set; } = "";
        public string LastBody { get; private set; } = "";
        public string LastAuthorization { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            LastUrl = request.RequestUri?.ToString() ?? "";
            LastAuthorization = request.Headers.Authorization?.ToString() ?? "";
            LastBody = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return _respond(request);
        }
    }

    private sealed class RecordingView : IDesktopViewHub
    {
        public byte[]? Bytes { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        public string? Format { get; private set; }

        public void RecordScreenshot(
            byte[] imageBytes,
            string format,
            int width,
            int height,
            string? path,
            string? source = null,
            string? action = null)
        {
            Bytes = imageBytes;
            Format = format;
            Width = width;
            Height = height;
        }

        public void RecordAction(string action, int? cursorX = null, int? cursorY = null)
        {
        }

        public void ClearCursor(string? action = null)
        {
        }

        public DesktopViewSnapshot GetSnapshot() =>
            new(false, null, "jpeg", 0, 0, null, null, null, null, true, "desktop");

        public byte[]? TryGetImageBytes() => Bytes;

        public byte[]? TryGetEyesImageBytes() => null;

        public string GalleryDirectory => "";

        public byte[]? TryGetGalleryImageBytes(string fileName) => null;
    }

    private sealed class RecordingAgent : IShadowDeskClient
    {
        public int Calls { get; private set; }
        public int OpenEditorCalls { get; private set; }

        public Task<ToolResult> ScreenshotAsync(IDesktopViewHub? view, CancellationToken ct = default) =>
            Hit();

        public Task<ToolResult> WindowsAsync(CancellationToken ct = default) => Hit();

        public Task<ToolResult> FocusAsync(string? title, CancellationToken ct = default) => Hit();

        public Task<ToolResult> OpenEditorAsync(CancellationToken ct = default)
        {
            Calls++;
            OpenEditorCalls++;
            return Task.FromResult(new ToolResult(true, "launched Unreal Editor", null));
        }

        public Task<ToolResult> ClickAsync(int x, int y, string button, int clicks, CancellationToken ct = default) =>
            Hit();

        public Task<ToolResult> DragAsync(
            int x1, int y1, int x2, int y2, string button, CancellationToken ct = default) => Hit();

        public Task<ToolResult> ScrollAsync(
            int x, int y, int deltaY, int deltaX, CancellationToken ct = default) => Hit();

        public Task<ToolResult> TypeAsync(string text, CancellationToken ct = default) => Hit();

        public Task<ToolResult> KeyAsync(string key, CancellationToken ct = default) => Hit();

        private Task<ToolResult> Hit()
        {
            Calls++;
            return Task.FromResult(new ToolResult(true, "ok", null));
        }
    }
}
