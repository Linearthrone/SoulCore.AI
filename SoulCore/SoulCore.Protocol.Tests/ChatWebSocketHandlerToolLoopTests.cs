using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SixLabors.ImageSharp;
using SoulCore.Adapters.Ws;
using SoulCore.Config;
using SoulCore.Core.Abstractions;
using SoulCore.Core.Safety;
using SoulCore.Host.Ws;
using SoulCore.Inference.Clients;
using SoulCore.Inference.Tooling;
using SoulCore.Inference.Tools.Desktop;
using SoulCore.Memory;
using SoulCore.Protocol;

namespace SoulCore.Protocol.Tests;

/// <summary>
/// Unit tests for the ChatWebSocketHandler tool-loop wiring (TASK-128).
/// Verifies the handler routes chat turns through the agent tool-loop
/// (CompleteWithToolsAsync) when UseToolLoop=true, falls back to the
/// single-shot CompleteAsync + keyword detectors when UseToolLoop=false,
/// and applies Strategy A double-trigger suppression (skips keyword
/// fallback for verb classes the model already called a tool for).
/// <para>
/// The WebSocket layer is faked with a <see cref="FakeWebSocket"/> subclass
/// so no network is hit. Inference/memory/charter/emotion/unreal are
/// faked with scripted stubs. These tests cover AC #1, #2, #3, #4, #7.
/// </para>
/// </summary>
public class ChatWebSocketHandlerToolLoopTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static ChatWsOptions MakeChatOptions(bool useToolLoop = true) => new()
    {
        Path = "/ws",
        StubWhenModelDown = false,
        UseToolLoop = useToolLoop
    };

    private static InferenceOptions MakeInferenceOptions() => new()
    {
        Enabled = true,
        BaseUrl = "http://127.0.0.1:11434",
        Model = "test-model",
        MaxToolIterations = 8,
        MaxTokens = 128,
        NumCtx = 0,
        ThinkEnabled = false
    };

    private static ChatWebSocketHandler MakeHandler(
        IInferenceClient inference,
        IToolRegistry toolRegistry,
        IUnrealVerbClient unreal,
        ChatWsOptions? chatOptions = null,
        IEmotionState? emotion = null,
        IMemoryStore? memory = null,
        IToolsAccessSettings? toolsAccess = null,
        IChatTranscriptStore? transcript = null,
        SoulCore.Host.Companion.ICompanionMediaService? media = null,
        SoulCore.Host.Loop.WorkTurnGate? turnGate = null,
        VoiceCallHandler? voiceCall = null)
    {
        emotion ??= new StubEmotionState();
        memory ??= new StubMemoryStore();
        var embeddings = new NullEmbeddingClient();
        var charter = new StubCharter();
        var soulLoop = new StubSoulLoop();
        var spendMeter = new SpendMeter();
        var driftWatcher = new DriftWatcher(15);
        var hub = new PresenceWsHub(new LoggerFactory().CreateLogger<PresenceWsHub>());
        var sessionHistory = new ChatSessionHistoryStore(40);
        var loggerFactory = new LoggerFactory();

        var chatOpts = Options.Create(chatOptions ?? MakeChatOptions());
        var infOpts = Options.Create(MakeInferenceOptions());
        var tools = toolsAccess
            ?? new ComputerControlGate(allowDesktopCapture: true, allowComputerControl: true);

        var contextBuilder = new ChatContextBuilder(
            memory,
            embeddings,
            charter,
            emotion,
            tools,
            loggerFactory.CreateLogger<ChatContextBuilder>());

        var emotionSnapshot = new EmotionSnapshotSender(
            emotion,
            loggerFactory.CreateLogger<EmotionSnapshotSender>());

        var postEffects = new ChatPostEffectsHandler(
            emotion,
            unreal,
            driftWatcher,
            loggerFactory.CreateLogger<ChatPostEffectsHandler>());

        var voiceOpts = Options.Create(new SoulCore.Config.VoiceOptions
        {
            Enabled = true,
            ApiKey = "test-key"
        });
        voiceCall ??= new VoiceCallHandler(
            new StubRealtimeSttFactory(),
            voiceOpts,
            loggerFactory.CreateLogger<VoiceCallHandler>(),
            turnGate: turnGate);

        var chatSend = new ChatSendHandler(
            inference,
            memory,
            embeddings,
            sessionHistory,
            toolRegistry,
            contextBuilder,
            emotionSnapshot,
            postEffects,
            spendMeter,
            chatOpts,
            infOpts,
            tools,
            loggerFactory.CreateLogger<ChatSendHandler>(),
            transcript: transcript,
            media: media,
            turnGate: turnGate,
            voiceCall: voiceCall);

        var emotionCorrect = new EmotionCorrectHandler(
            emotion,
            memory,
            emotionSnapshot,
            loggerFactory.CreateLogger<EmotionCorrectHandler>());

        var loopTick = new LoopTickHandler(
            soulLoop,
            loggerFactory.CreateLogger<LoopTickHandler>());

        var runner = new ChatWebSocketSessionRunner(
            hub,
            emotionSnapshot,
            chatSend,
            emotionCorrect,
            loopTick,
            voiceCall,
            loggerFactory.CreateLogger<ChatWebSocketSessionRunner>());

        return new ChatWebSocketHandler(runner);
    }

    private sealed class StubRealtimeSttFactory : SoulCore.Host.Voice.IRealtimeSttSessionFactory
    {
        public Task<SoulCore.Host.Voice.IRealtimeSttSession> StartAsync(
            Func<string, bool, CancellationToken, Task> onTranscript,
            CancellationToken cancellationToken = default)
            => Task.FromResult<SoulCore.Host.Voice.IRealtimeSttSession>(new StubRealtimeSttSession());
    }

    private sealed class StubRealtimeSttSession : SoulCore.Host.Voice.IRealtimeSttSession
    {
        public Task SendAudioAsync(ReadOnlyMemory<byte> pcmOrEncoded, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task FinishAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task FlushUtteranceAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static string ChatSendFrame(string text, string? sessionId = null) =>
        sessionId is null
            ? SoulCoreFrame.Create(SoulCoreFrameTypes.ChatSend, new { text }).ToJson()
            : SoulCoreFrame.Create(SoulCoreFrameTypes.ChatSend, new { text, sessionId }).ToJson();

    private static string VoiceCallStartFrame() =>
        SoulCoreFrame.Create(SoulCoreFrameTypes.VoiceCallStart, new { }).ToJson();

    private static List<SoulCoreFrame> ParseOutboundFrames(List<string> rawFrames)
    {
        var frames = new List<SoulCoreFrame>(rawFrames.Count);
        foreach (var raw in rawFrames)
        {
            if (SoulCoreFrame.TryParse(raw, out var f) && f is not null)
                frames.Add(f);
        }
        return frames;
    }

    private static async Task<List<SoulCoreFrame>> RunOneChatTurnAsync(
        ChatWebSocketHandler handler,
        string userText,
        CancellationTokenSource? externalCts = null,
        string? sessionId = null)
    {
        var inboundFrames = new[]
        {
            Encoding.UTF8.GetBytes(ChatSendFrame(userText, sessionId)),
            Array.Empty<byte>() // sentinel — FakeWebSocket signals close after the send frame
        };
        var socket = new FakeWebSocket(inboundFrames);
        using var ownedCts = externalCts is null ? new CancellationTokenSource(TimeSpan.FromSeconds(5)) : null;
        var cts = externalCts ?? ownedCts!;
        await handler.RunAsync(socket, cts.Token).ConfigureAwait(false);
        return ParseOutboundFrames(socket.SentFrames);
    }

    // ---------------------------------------------------------------------
    // AC #1 + #7: UseToolLoop=true routes through CompleteWithToolsAsync
    // and emits chat.done with the loop's final text.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task UseToolLoop_True_RoutesThroughToolLoop_EmitsChatDone()
    {
        var inference = new ScriptedInferenceClient
        {
            CompleteWithToolsReply = "tool-loop reply"
        };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(inference, registry, unreal, MakeChatOptions(useToolLoop: true));

        var frames = await RunOneChatTurnAsync(handler, "hello victoria");

        // The handler MUST have called CompleteWithToolsAsync for the chat turn.
        // The stored episode is a factual record and does not make a second model call.
        Assert.True(inference.CompleteWithToolsCalled, "CompleteWithToolsAsync should be called for the chat turn when UseToolLoop=true");
        // A chat.done frame must be present with the loop's reply text.
        var done = frames.FirstOrDefault(f => f.Type == SoulCoreFrameTypes.ChatDone);
        Assert.NotNull(done);
        Assert.Equal("tool-loop reply", done!.Payload?.GetProperty("text").GetString());
        Assert.Equal("ollama", done.Payload?.GetProperty("provider").GetString());
    }

    [Fact]
    public async Task DeskTurn_WithScreenshot_ChatDoneCarriesMediaId_AndTranscriptStoresIt()
    {
        var png = MakeTinyPng();
        var mediaDir = Path.Combine(Path.GetTempPath(), "soulcore-desk-media", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(mediaDir);
        try
        {
            var media = MakeCompanionMedia(mediaDir);
            var transcript = new ScriptedTranscript();
            var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "The lesson page is open." };
            var registry = new ToolRegistry(new ITool[] { new FakeScreenshotTool(png) });
            var handler = MakeHandler(
                inference,
                registry,
                new RecordingUnrealVerbClient(),
                MakeChatOptions(useToolLoop: true),
                transcript: transcript,
                media: media);

            var frames = await RunOneChatTurnAsync(handler, "please do the classwork");
            var done = frames.LastOrDefault(f => f.Type == SoulCoreFrameTypes.ChatDone);
            Assert.NotNull(done);
            Assert.True(done!.Payload?.GetProperty("hasMedia").GetBoolean());
            var mediaId = done.Payload?.GetProperty("mediaId").GetString();
            Assert.False(string.IsNullOrWhiteSpace(mediaId));
            Assert.True(media.TryGetFile(mediaId!, out var path, out var meta));
            Assert.True(File.Exists(path));
            Assert.Equal(png.Length, new FileInfo(path).Length);
            Assert.Equal("image/png", meta!.ContentType);

            var assistant = Assert.Single(transcript.Recent, r => r.Role == "assistant");
            Assert.Equal(mediaId, assistant.MediaId);
        }
        finally
        {
            try { Directory.Delete(mediaDir, recursive: true); } catch { /* temp cleanup */ }
        }
    }

    [Fact]
    public async Task DeskTurn_WithoutScreenshot_ChatDoneStaysTextOnly()
    {
        var mediaDir = Path.Combine(Path.GetTempPath(), "soulcore-desk-media", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(mediaDir);
        try
        {
            var media = MakeCompanionMedia(mediaDir);
            var transcript = new ScriptedTranscript();
            var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "Hello." };
            var handler = MakeHandler(
                inference,
                new ToolRegistry(Array.Empty<ITool>()),
                new RecordingUnrealVerbClient(),
                MakeChatOptions(useToolLoop: true),
                transcript: transcript,
                media: media);

            var frames = await RunOneChatTurnAsync(handler, "hello victoria");
            var done = frames.FirstOrDefault(f => f.Type == SoulCoreFrameTypes.ChatDone);
            Assert.NotNull(done);
            Assert.False(done!.Payload?.TryGetProperty("mediaId", out var mediaEl) == true
                         && mediaEl.ValueKind == JsonValueKind.String
                         && !string.IsNullOrWhiteSpace(mediaEl.GetString()));
            Assert.False(done.Payload?.TryGetProperty("hasMedia", out var hasEl) == true
                         && hasEl.ValueKind == JsonValueKind.True);

            var assistant = Assert.Single(transcript.Recent, r => r.Role == "assistant");
            Assert.Null(assistant.MediaId);
        }
        finally
        {
            try { Directory.Delete(mediaDir, recursive: true); } catch { /* temp cleanup */ }
        }
    }

    private static SoulCore.Host.Companion.CompanionMediaService MakeCompanionMedia(string mediaDir)
    {
        var opts = Options.Create(new SoulCore.Config.CompanionOptions { MediaStorePath = mediaDir });
        var comfy = new SoulCore.Host.Companion.ComfyUiClient(
            new HttpClient(),
            opts,
            new LoggerFactory().CreateLogger<SoulCore.Host.Companion.ComfyUiClient>());
        return new SoulCore.Host.Companion.CompanionMediaService(
            comfy,
            opts,
            new NullCompanionOutbound(),
            new LoggerFactory().CreateLogger<SoulCore.Host.Companion.CompanionMediaService>());
    }

    private static byte[] MakeTinyPng()
    {
        using var img = new Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(8, 6);
        using var ms = new MemoryStream();
        img.SaveAsPng(ms);
        return ms.ToArray();
    }

    // ---------------------------------------------------------------------
    // BED-162 / ISSUE-001: NL workflow prompts force tool_choice + agency guidance
    // ---------------------------------------------------------------------

    [Fact]
    public async Task WorkflowNlCreate_ForcesWorkflowCreate_AndAppendsAgencyGuidance()
    {
        var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "created" };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(inference, registry, unreal, MakeChatOptions(useToolLoop: true));

        await RunOneChatTurnAsync(
            handler,
            "create a workflow to: 1) recall a memory, 2) speak the memory");

        Assert.True(inference.CompleteWithToolsCalled);
        Assert.Equal("workflow_create", inference.LastLoopOptions?.ForceToolName);
        Assert.Contains("[Tools]", inference.LastSystemContent ?? "", StringComparison.Ordinal);
        Assert.Contains("workflow_create", inference.LastSystemContent ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task WorkflowNlExecute_ForcesWorkflowExecute()
    {
        var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "ran" };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(inference, registry, unreal, MakeChatOptions(useToolLoop: true));

        await RunOneChatTurnAsync(handler, "run that workflow");

        Assert.True(inference.CompleteWithToolsCalled);
        Assert.Equal("workflow_execute", inference.LastLoopOptions?.ForceToolName);
    }

    [Fact]
    public async Task WorkflowNlRunAgain_ForcesWorkflowExecute()
    {
        var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "complete" };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(inference, registry, unreal, MakeChatOptions(useToolLoop: true));

        await RunOneChatTurnAsync(handler, "run that workflow again");

        Assert.Equal("workflow_execute", inference.LastLoopOptions?.ForceToolName);
    }

    [Fact]
    public async Task NonWorkflowChat_DoesNotForceToolChoice()
    {
        var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "hi" };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(inference, registry, unreal, MakeChatOptions(useToolLoop: true));

        await RunOneChatTurnAsync(handler, "hello victoria");

        Assert.True(inference.CompleteWithToolsCalled);
        Assert.Null(inference.LastLoopOptions?.ForceToolName);
    }

    [Fact]
    public async Task DesktopNlOpenChrome_VmNative_ForcesDesktopOpenApp()
    {
        // Desk product: BrowserBackend=native → "open Chrome" opens guest Firefox via desktop_open_app.
        var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "Opened Firefox in the VM." };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var native = new ComputerControlGate(
            allowDesktopCapture: true,
            allowBrowserCapture: true,
            allowComputerControl: true,
            allowMt4Read: false,
            allowMt4Trade: false,
            browserBackend: "native",
            desktopTargetWindowTitle: "KsDevice");
        var handler = MakeHandler(
            inference, registry, unreal, MakeChatOptions(useToolLoop: true),
            toolsAccess: native);

        await RunOneChatTurnAsync(handler, "open Google Chrome");

        Assert.True(inference.CompleteWithToolsCalled);
        Assert.Equal("desktop_open_app", inference.LastLoopOptions?.ForceToolName);
        Assert.Contains("[Computer]", inference.LastSystemContent ?? "", StringComparison.Ordinal);
        Assert.Contains("KsDevice", inference.LastSystemContent ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain(
            "BE102 and Maestro classwork are finished until Kayleigh says the next course is open",
            inference.LastSystemContent ?? "",
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClassworkAsk_VmNative_ForcesDesktopScreenshot()
    {
        var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "Looking at the guest lesson." };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var native = new ComputerControlGate(
            allowDesktopCapture: true,
            allowBrowserCapture: true,
            allowComputerControl: true,
            allowMt4Read: false,
            allowMt4Trade: false,
            browserBackend: "native",
            desktopTargetWindowTitle: "KsDevice");
        var handler = MakeHandler(
            inference, registry, unreal, MakeChatOptions(useToolLoop: true),
            toolsAccess: native);

        await RunOneChatTurnAsync(handler, "please do the classwork, the VM is open and the lesson is started");

        Assert.True(inference.CompleteWithToolsCalled);
        Assert.Equal("desktop_screenshot", inference.LastLoopOptions?.ForceToolName);
        Assert.DoesNotContain(
            "Do not open Maestro or the Learn tab on your own",
            inference.LastSystemContent ?? "",
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("BE103 is finished")]
    [InlineData("leave maestro alone until the next course")]
    [InlineData("don't open maestro")]
    public async Task CourseClosedAsk_VmNative_DoesNotForceDesktopScreenshot(string text)
    {
        var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "Hands off the course." };
        var native = new ComputerControlGate(
            allowDesktopCapture: true,
            allowBrowserCapture: true,
            allowComputerControl: true,
            allowMt4Read: false,
            allowMt4Trade: false,
            browserBackend: "native",
            desktopTargetWindowTitle: "KsDevice");
        var handler = MakeHandler(
            inference, new ToolRegistry(Array.Empty<ITool>()), new RecordingUnrealVerbClient(),
            MakeChatOptions(useToolLoop: true),
            toolsAccess: native);

        await RunOneChatTurnAsync(handler, text);

        Assert.NotEqual("desktop_screenshot", inference.LastLoopOptions?.ForceToolName);
    }

    [Fact]
    public async Task ClassworkAsk_AfterPriorSqlLesson_DoesNotRequireNamingFirstExercise()
    {
        var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "Continuing the visible SQL exercise." };
        var native = new ComputerControlGate(
            allowDesktopCapture: true,
            allowBrowserCapture: true,
            allowComputerControl: true,
            allowMt4Read: false,
            allowMt4Trade: false,
            browserBackend: "native",
            desktopTargetWindowTitle: "KsDevice");
        var transcript = new ScriptedTranscript();
        transcript.Recent.Add(new ChatTranscriptMessage(
            1, "presence-local", "user", "the next course is BE103, databases",
            "2026-12-15T18:00:00Z", "desk", null, null));
        transcript.Recent.Add(new ChatTranscriptMessage(
            2, "presence-local", "assistant",
            "Looking at the Maestro SQL lesson. The SELECT check is on screen.",
            "2026-12-16T16:40:00Z", "desk", null, null));
        transcript.Recent.Add(new ChatTranscriptMessage(
            3, "presence-local", "user", "clean up my inbox",
            "2026-12-20T12:10:00Z", "desk", null, null));
        transcript.Recent.Add(new ChatTranscriptMessage(
            4, "presence-local", "assistant", "Checking the inbox.",
            "2026-12-20T12:11:00Z", "desk", null, null));
        transcript.Recent.Add(new ChatTranscriptMessage(
            5, "presence-local", "assistant", "The kettle just clicked. I thought of you.",
            "2026-12-20T12:37:00Z", "proactive", null, null));

        var handler = MakeHandler(
            inference,
            new ToolRegistry(Array.Empty<ITool>()),
            new RecordingUnrealVerbClient(),
            MakeChatOptions(useToolLoop: true),
            toolsAccess: native,
            transcript: transcript);

        await RunOneChatTurnAsync(
            handler,
            "please do the classwork, the VM is open and the lesson is started",
            sessionId: "presence-local");

        var preamble = inference.LastSystemContent ?? "";
        Assert.Equal("desktop_screenshot", inference.LastLoopOptions?.ForceToolName);
        Assert.Contains("[Last lesson]", preamble, StringComparison.Ordinal);
        Assert.Contains("Maestro SQL lesson", preamble, StringComparison.Ordinal);
        Assert.Contains("BE103", preamble, StringComparison.Ordinal);
        Assert.Contains("Current classwork is BE103, databases", preamble, StringComparison.Ordinal);
        Assert.Contains("Do not ask which lesson or what is first", preamble, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "BE102 and Maestro classwork are finished until Kayleigh says the next course is open",
            preamble,
            StringComparison.Ordinal);
        Assert.DoesNotContain("BE102 is the current", preamble, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MailCleanupAsk_ForcesEmailInbox()
    {
        var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "Checking the inbox." };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(inference, registry, unreal, MakeChatOptions(useToolLoop: true));

        await RunOneChatTurnAsync(handler, "clean up my inbox");

        Assert.True(inference.CompleteWithToolsCalled);
        Assert.Equal("email_inbox", inference.LastLoopOptions?.ForceToolName);
    }

    [Fact]
    public async Task EmptyTheMailAsk_ForcesEmailInbox()
    {
        var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "Checking the inbox." };
        var handler = MakeHandler(
            inference,
            new ToolRegistry(Array.Empty<ITool>()),
            new RecordingUnrealVerbClient(),
            MakeChatOptions(useToolLoop: true));

        await RunOneChatTurnAsync(handler, "empty the mail");

        Assert.True(inference.CompleteWithToolsCalled);
        Assert.Equal("email_inbox", inference.LastLoopOptions?.ForceToolName);
    }

    [Fact]
    public async Task DesktopNlOpenChrome_PlaywrightOverride_ForcesBrowserNavigate()
    {
        var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "Opened Playwright." };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var playwright = new ComputerControlGate(
            allowDesktopCapture: true,
            allowBrowserCapture: true,
            allowComputerControl: true,
            allowMt4Read: false,
            allowMt4Trade: false,
            desktopTargetWindowTitle: "KsDevice",
            browserBackend: "playwright");
        var handler = MakeHandler(
            inference, registry, unreal, MakeChatOptions(useToolLoop: true),
            toolsAccess: playwright);

        await RunOneChatTurnAsync(handler, "open Google Chrome");

        Assert.True(inference.CompleteWithToolsCalled);
        Assert.Equal("browser_navigate", inference.LastLoopOptions?.ForceToolName);
        Assert.Contains("WEB IS NOT THE VM", inference.LastSystemContent ?? "", StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------------
    // BED-167 / ISSUE-003: NL MT4 status → ForceToolName=mt4_status
    // (Avenue B PreferHermes→Ollama too; exclusivity via BED-165)
    // ---------------------------------------------------------------------

    [Fact]
    public async Task Mt4NlStatus_ForcesMt4Status_AndAgencyMentionsTool()
    {
        var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "connected" };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(inference, registry, unreal, MakeChatOptions(useToolLoop: true));

        await RunOneChatTurnAsync(handler, "what's my MT4 status?");

        Assert.True(inference.CompleteWithToolsCalled);
        Assert.Equal("mt4_status", inference.LastLoopOptions?.ForceToolName);
        Assert.Contains("mt4_status", inference.LastSystemContent ?? "", StringComparison.Ordinal);
        Assert.Contains("task_create", inference.LastSystemContent ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreferHermes_Mt4NlStatus_ForcesMt4Status_OnOllamaLoop()
    {
        var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "mt4 ok" };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(
            inference, registry, unreal,
            MakeChatOptions(useToolLoop: true));

        await RunOneChatTurnAsync(handler, "what's my MT4 status?");

        // BED-185: PreferHermes option retained for config compat; Ollama tool-loop only.
        Assert.True(inference.CompleteWithToolsCalled);
        Assert.Equal("mt4_status", inference.LastLoopOptions?.ForceToolName);
    }

    [Fact]
    public async Task TaskStatusPrompt_DoesNotForceMt4Status()
    {
        var inference = new ScriptedInferenceClient { CompleteWithToolsReply = "todo" };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(inference, registry, unreal, MakeChatOptions(useToolLoop: true));

        await RunOneChatTurnAsync(handler, "what's the status of that task?");

        Assert.True(inference.CompleteWithToolsCalled);
        Assert.Null(inference.LastLoopOptions?.ForceToolName);
    }

    // ---------------------------------------------------------------------
    // AC #2: UseToolLoop=false falls back to single-shot CompleteAsync
    // (no regression — pre-tool-loop behavior).
    // ---------------------------------------------------------------------

    [Fact]
    public async Task UseToolLoop_False_FallsBackToCompleteAsync_EmitsChatDone()
    {
        var inference = new ScriptedInferenceClient
        {
            CompleteAsyncReply = "single-shot reply"
        };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(inference, registry, unreal, MakeChatOptions(useToolLoop: false));

        var frames = await RunOneChatTurnAsync(handler, "hello victoria");

        // The handler MUST NOT have called CompleteWithToolsAsync for the chat turn.
        // CompleteAsync is the single-shot chat reply. The stored episode does not call it again.
        Assert.False(inference.CompleteWithToolsCalled, "CompleteWithToolsAsync should NOT be called when UseToolLoop=false");
        var done = frames.FirstOrDefault(f => f.Type == SoulCoreFrameTypes.ChatDone);
        Assert.NotNull(done);
        Assert.Equal("single-shot reply", done!.Payload?.GetProperty("text").GetString());
    }

    // ---------------------------------------------------------------------
    // BED-185: PreferHermes is ignored — always Ollama tool-loop; never MCP
    // preflight / gateway-offline fail-fast / Hermes CompleteWithToolsAsync.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task PreferHermes_True_IsIgnored_UsesOllamaToolLoop()
    {
        var inference = new ScriptedInferenceClient
        {
            CompleteWithToolsReply = "ollama preferhermes reply"
        };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(
            inference, registry, unreal,
            MakeChatOptions(useToolLoop: true));

        var frames = await RunOneChatTurnAsync(handler, "hello via preferhermes avenue b");

        Assert.True(inference.CompleteWithToolsCalled);
        var done = frames.FirstOrDefault(f => f.Type == SoulCoreFrameTypes.ChatDone);
        Assert.NotNull(done);
        Assert.Equal("ollama preferhermes reply", done!.Payload?.GetProperty("text").GetString());
        Assert.Equal("ollama", done.Payload?.GetProperty("provider").GetString());
    }

    [Fact]
    public async Task PreferHermes_HermesMcpDown_StillRunsOllamaToolLoop()
    {
        var inference = new ScriptedInferenceClient
        {
            CompleteWithToolsReply = "ollama ok despite hermes down"
        };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var native = new ComputerControlGate(
            allowDesktopCapture: true,
            allowBrowserCapture: true,
            allowComputerControl: true,
            allowMt4Read: false,
            allowMt4Trade: false,
            browserBackend: "native",
            desktopTargetWindowTitle: "KsDevice");
        var handler = MakeHandler(
            inference, registry, unreal,
            MakeChatOptions(useToolLoop: true),
            toolsAccess: native);

        var frames = await RunOneChatTurnAsync(handler, "open chrome and go to https://example.com");

        Assert.True(inference.CompleteWithToolsCalled,
            "BED-185: PreferHermes must not block Ollama / desktop_open_app");
        var err = frames.FirstOrDefault(f => f.Type == SoulCoreFrameTypes.Error);
        Assert.Null(err);
        var done = frames.FirstOrDefault(f => f.Type == SoulCoreFrameTypes.ChatDone);
        Assert.NotNull(done);
        Assert.Equal("ollama ok despite hermes down", done!.Payload?.GetProperty("text").GetString());
        Assert.Equal("desktop_open_app", inference.LastLoopOptions?.ForceToolName);
    }

    // ---------------------------------------------------------------------
    // AC #4: Strategy A — when the model calls a tool whose name maps to a
    // verb class, the keyword fallback for that class is skipped (no double
    // side-effect). We verify by recording the Unreal verb calls.
    // ---------------------------------------------------------------------

    [Fact]
    public async Task StrategyA_AnimationToolFired_SkipsAnimationKeywordFallback()
    {
        // The model calls `play_animation` (a registered tool). The user text
        // also contains "wave" (animation keyword). Strategy A must skip the
        // keyword fallback so Victoria does not double-wave.
        var playAnim = new FakeAnimationTool();
        var registry = new ToolRegistry(new ITool[] { playAnim });
        var inference = new ScriptedInferenceClient
        {
            // The tool-loop "calls" the tool then returns text. We simulate
            // by having the registry dispatch record the call; the inference
            // stub just returns the final text.
            CompleteWithToolsReply = "I waved at you."
        };
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(inference, registry, unreal, MakeChatOptions(useToolLoop: true));

        var frames = await RunOneChatTurnAsync(handler, "wave hello");

        // The tool was dispatched (the loop called play_animation).
        Assert.True(playAnim.WasCalled, "play_animation tool should have been dispatched by the loop");
        // The keyword fallback DetectAnimationIntent("wave hello") would normally
        // fire PlayAnimationAsync("wave"). Strategy A skips it because a tool in
        // the animation class fired this turn. So Unreal should NOT have received
        // a PlayAnimationAsync from the keyword path.
        Assert.Empty(unreal.PlayAnimationCalls);
        // chat.done still emitted.
        var done = frames.FirstOrDefault(f => f.Type == SoulCoreFrameTypes.ChatDone);
        Assert.NotNull(done);
    }

    [Fact]
    public async Task StrategyA_NoToolFired_KeywordFallbackStillRuns()
    {
        // No tools registered → no tool can fire → keyword fallback must still
        // run (current behavior preserved for the no-tool case).
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var inference = new ScriptedInferenceClient
        {
            CompleteWithToolsReply = "I waved."
        };
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(inference, registry, unreal, MakeChatOptions(useToolLoop: true));

        var frames = await RunOneChatTurnAsync(handler, "wave hello");

        // No tool fired, so the keyword fallback runs and dispatches the animation.
        Assert.Single(unreal.PlayAnimationCalls);
        Assert.Equal("wave", unreal.PlayAnimationCalls[0]);
    }

    [Fact]
    public async Task StrategyA_LocoToolFired_SkipsLocoKeywordFallback()
    {
        var moveTool = new FakeMoveTool();
        var registry = new ToolRegistry(new ITool[] { moveTool });
        var inference = new ScriptedInferenceClient
        {
            CompleteWithToolsReply = "I walked forward."
        };
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(inference, registry, unreal, MakeChatOptions(useToolLoop: true));

        var frames = await RunOneChatTurnAsync(handler, "walk forward");

        Assert.True(moveTool.WasCalled, "move_to tool should have been dispatched");
        // Keyword fallback DetectLocoIntent("walk forward") would fire LocoAsync.
        // Strategy A skips it because a loco-class tool fired.
        Assert.Empty(unreal.LocoCalls);
    }

    // ---------------------------------------------------------------------
    // AC #5: speak auto-play preserved (Unreal SpeakAsync called with reply).
    // ---------------------------------------------------------------------

    [Fact]
    public async Task SpeakAutoPlay_StillEmitsSpeakAsyncWithReply()
    {
        var inference = new ScriptedInferenceClient
        {
            CompleteWithToolsReply = "the reply text"
        };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(inference, registry, unreal, MakeChatOptions(useToolLoop: true));

        await RunOneChatTurnAsync(handler, "say something");

        Assert.Single(unreal.SpeakCalls);
        Assert.Equal("the reply text", unreal.SpeakCalls[0]);
    }

    /// <summary>
    /// TASK-156 / QA-130 AC7: after chat.done, RequestAborted (dying WS CT) must not
    /// prevent SpeakAsync. Simulates abort during post-chat episodic write; emotion
    /// GetAsync would throw on a cancelled CT (mirrors SqliteMemoryStore). Speak must
    /// still be recorded on the unreal stub (UE connected not required for Pass).
    /// </summary>
    [Fact]
    public async Task SpeakAutoPlay_StillRuns_WhenRequestAbortedAfterChatDone()
    {
        using var requestCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var inference = new ScriptedInferenceClient
        {
            CompleteWithToolsReply = "Hello."
        };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient { IsConnectedOverride = false };
        var emotion = new CtSensitiveEmotionState();
        var memory = new AbortOnEpisodicWriteMemoryStore(requestCts);
        var handler = MakeHandler(
            inference, registry, unreal,
            MakeChatOptions(useToolLoop: true),
            emotion, memory);

        var frames = await RunOneChatTurnAsync(handler, "Say hello...", requestCts);

        var done = frames.FirstOrDefault(f => f.Type == SoulCoreFrameTypes.ChatDone);
        Assert.NotNull(done);
        Assert.Equal("Hello.", done!.Payload?.GetProperty("text").GetString());
        // Speak starts before bookkeeping; a cancelled request CT must not block it.
        Assert.Single(unreal.SpeakCalls);
        Assert.Equal("Hello.", unreal.SpeakCalls[0]);
        Assert.False(unreal.IsConnected, "UE connected must not be required for SpeakAsync attempt");

        // Background episodic write still fires and may cancel the request CT after speak.
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (!requestCts.IsCancellationRequested && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.True(requestCts.IsCancellationRequested, "background episodic write should still abort request CT");
    }

    /// <summary>
    /// Call body/emotion effects run under the turn's work token (not after gate release).
    /// Interrupt mid-loco must skip completing movement from the superseded turn.
    /// </summary>
    [Fact]
    public async Task CallPostEffects_Skipped_WhenTurnInterruptedBeforeLocoCompletes()
    {
        var turnGate = new SoulCore.Host.Loop.WorkTurnGate();
        var unreal = new InterruptOnLocoUnrealVerbClient(turnGate);
        var inference = new ScriptedInferenceClient
        {
            CompleteWithToolsReply = "On my way."
        };
        var handler = MakeHandler(
            inference,
            new ToolRegistry(Array.Empty<ITool>()),
            unreal,
            MakeChatOptions(useToolLoop: true),
            turnGate: turnGate);

        var inbound = new[]
        {
            Encoding.UTF8.GetBytes(VoiceCallStartFrame()),
            Encoding.UTF8.GetBytes(ChatSendFrame("walk forward please")),
            Array.Empty<byte>()
        };
        var socket = new FakeWebSocket(inbound);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await handler.RunAsync(socket, cts.Token);

        await unreal.LocoEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(0, unreal.LocoCompleted);
        Assert.Empty(unreal.LocoCalls);
    }

    /// <summary>
    /// Without interrupt, Call still applies keyword loco (speak stays on the early stream path).
    /// </summary>
    [Fact]
    public async Task CallPostEffects_ApplyLoco_WhenTurnNotInterrupted()
    {
        var turnGate = new SoulCore.Host.Loop.WorkTurnGate();
        var unreal = new RecordingUnrealVerbClient();
        var inference = new ScriptedInferenceClient
        {
            CompleteWithToolsReply = "Heading over."
        };
        var handler = MakeHandler(
            inference,
            new ToolRegistry(Array.Empty<ITool>()),
            unreal,
            MakeChatOptions(useToolLoop: true),
            turnGate: turnGate);

        var inbound = new[]
        {
            Encoding.UTF8.GetBytes(VoiceCallStartFrame()),
            Encoding.UTF8.GetBytes(ChatSendFrame("walk forward please")),
            Array.Empty<byte>()
        };
        var socket = new FakeWebSocket(inbound);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await handler.RunAsync(socket, cts.Token);

        Assert.Single(unreal.LocoCalls);
        Assert.Empty(unreal.SpeakCalls);
    }

    /// <summary>
    /// Stub Call replies still get non-speech post-effects (outside the usedStub bookkeeping guard).
    /// </summary>
    [Fact]
    public async Task CallPostEffects_ApplyLoco_ForStubReply()
    {
        var turnGate = new SoulCore.Host.Loop.WorkTurnGate();
        var unreal = new RecordingUnrealVerbClient();
        var inference = new ThrowingInferenceClient();
        var handler = MakeHandler(
            inference,
            new ToolRegistry(Array.Empty<ITool>()),
            unreal,
            new ChatWsOptions
            {
                Path = "/ws",
                StubWhenModelDown = true,
                UseToolLoop = true
            },
            turnGate: turnGate);

        var inbound = new[]
        {
            Encoding.UTF8.GetBytes(VoiceCallStartFrame()),
            Encoding.UTF8.GetBytes(ChatSendFrame("walk forward please")),
            Array.Empty<byte>()
        };
        var socket = new FakeWebSocket(inbound);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await handler.RunAsync(socket, cts.Token);

        Assert.Single(unreal.LocoCalls);
    }

    [Fact]
    public async Task CallPostEffects_HonorsCancellationToken_WhenAudibleSpeakFalse()
    {
        var unreal = new RecordingUnrealVerbClient();
        var postEffects = new ChatPostEffectsHandler(
            new StubEmotionState(),
            unreal,
            new DriftWatcher(15),
            new LoggerFactory().CreateLogger<ChatPostEffectsHandler>());

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            postEffects.ApplyAsync(
                "walk forward",
                "ok",
                new HashSet<string>(StringComparer.Ordinal),
                cts.Token,
                audibleSpeak: false));

        Assert.Empty(unreal.LocoCalls);
        Assert.Empty(unreal.SpeakCalls);
    }

    // ---------------------------------------------------------------------
    // AC #6: empty tools registry → tool-loop behaves like single-shot
    // (model returns text in one round-trip; no tools dispatched).
    // ---------------------------------------------------------------------

    [Fact]
    public async Task EmptyToolRegistry_ToolLoopBehavesLikeSingleShot()
    {
        var inference = new ScriptedInferenceClient
        {
            CompleteWithToolsReply = "no tools, just text"
        };
        var registry = new ToolRegistry(Array.Empty<ITool>());
        var unreal = new RecordingUnrealVerbClient();
        var handler = MakeHandler(inference, registry, unreal, MakeChatOptions(useToolLoop: true));

        var frames = await RunOneChatTurnAsync(handler, "hi");

        Assert.True(inference.CompleteWithToolsCalled);
        Assert.Empty(inference.ToolDispatches);
        var done = frames.FirstOrDefault(f => f.Type == SoulCoreFrameTypes.ChatDone);
        Assert.NotNull(done);
        Assert.Equal("no tools, just text", done!.Payload?.GetProperty("text").GetString());
    }

    [Fact]
    public async Task ColdStart_ReplaysTranscript_AndStoresWhatWasSaid()
    {
        var inference = new ScriptedInferenceClient
        {
            CompleteWithToolsReply = "Continuing from the video."
        };
        var memory = new StubMemoryStore();
        var transcript = new ScriptedTranscript();
        transcript.Recent.Add(new ChatTranscriptMessage(
            1, "presence-local", "user", "did you finish the video yet?",
            "2026-10-25T15:08:41Z", "desk", null, null));
        transcript.Recent.Add(new ChatTranscriptMessage(
            2, "presence-local", "assistant", "I am watching the Tree Stories video.",
            "2026-10-25T15:10:11Z", "desk", null, null));

        var handler = MakeHandler(
            inference,
            new ToolRegistry(Array.Empty<ITool>()),
            new RecordingUnrealVerbClient(),
            MakeChatOptions(useToolLoop: true),
            memory: memory,
            transcript: transcript);

        await RunOneChatTurnAsync(handler, "continue the lesson", sessionId: "presence-local");

        Assert.Contains("[Where we left off]", inference.LastSystemContent ?? "", StringComparison.Ordinal);
        Assert.Contains("Tree Stories", inference.LastSystemContent ?? "", StringComparison.Ordinal);
        Assert.Contains(
            inference.LastMessages,
            m => m.Role == "user" && (m.Content ?? "").Contains("did you finish the video yet?", StringComparison.Ordinal));
        Assert.Contains(
            inference.LastMessages,
            m => m.Role == "assistant" && (m.Content ?? "").Contains("Tree Stories", StringComparison.Ordinal));
        Assert.False(inference.CompleteAsyncCalled);

        // Episodic write is backgrounded after speak — wait briefly for it.
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (memory.Written.Count == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        var episode = Assert.Single(memory.Written);
        Assert.Contains("Kayleigh said: continue the lesson", episode, StringComparison.Ordinal);
        Assert.Contains("I replied: Continuing from the video.", episode, StringComparison.Ordinal);
        Assert.DoesNotContain("I felt", episode, StringComparison.Ordinal);

        await RunOneChatTurnAsync(handler, "keep going", sessionId: "presence-local");

        var videoAsks = inference.LastMessages.Count(m =>
            m.Role == "user" && (m.Content ?? "").Contains("did you finish the video yet?", StringComparison.Ordinal));
        Assert.Equal(1, videoAsks);
    }

    // ---------- stubs ----------

    private sealed class ScriptedInferenceClient : IInferenceClient
    {
        public string CompleteAsyncReply { get; set; } = "default";
        public string CompleteWithToolsReply { get; set; } = "default-tool-loop";
        public bool CompleteAsyncCalled { get; private set; }
        public bool CompleteWithToolsCalled { get; private set; }
        public List<string> ToolDispatches { get; } = new();
        public ToolLoopOptions? LastLoopOptions { get; private set; }
        public string? LastSystemContent { get; private set; }
        public IReadOnlyList<ChatMessage> LastMessages { get; private set; } = Array.Empty<ChatMessage>();

        public Task<string> CompleteAsync(
            string prompt, string? systemPreamble = null,
            CancellationToken cancellationToken = default, int? maxTokens = null)
        {
            CompleteAsyncCalled = true;
            return Task.FromResult(CompleteAsyncReply);
        }

        public Task<string> CompleteWithToolsAsync(
            IReadOnlyList<ChatMessage> messages,
            IReadOnlyList<ToolDefinition> tools,
            IToolRegistry registry,
            CancellationToken cancellationToken = default,
            ToolLoopOptions? loopOptions = null)
        {
            CompleteWithToolsCalled = true;
            LastLoopOptions = loopOptions;
            LastSystemContent = messages.FirstOrDefault(m => m.Role == "system")?.Content;
            LastMessages = messages.ToList();
            // Simulate dispatching any registered tools so Strategy A sees them.
            var defs = registry.GetDefinitions();
            foreach (var d in defs)
            {
                ToolDispatches.Add(d.Name);
                registry.ExecuteAsync(d.Name, default, cancellationToken).GetAwaiter().GetResult();
            }
            return Task.FromResult(CompleteWithToolsReply);
        }
    }

    private sealed class FakeScreenshotTool : ITool
    {
        private readonly byte[] _png;

        public FakeScreenshotTool(byte[] png) => _png = png;

        public ToolDefinition Definition { get; } = new(
            Name: "desktop_screenshot",
            Description: "Capture the guest framebuffer.",
            Parameters: JsonDocument.Parse("""{"type":"object","properties":{}}""").RootElement.Clone());

        public Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default) =>
            Task.FromResult(new ToolResult(true, "captured 8x6", new { bytes = _png, format = "png" }));
    }

    private sealed class NullCompanionOutbound : SoulCore.Host.Companion.ICompanionOutboundMessenger
    {
        public Task<SoulCore.Host.Companion.CompanionOutboundResult> PushAsync(
            string text,
            string? contactId = null,
            string? mediaId = null,
            bool streamDelta = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new SoulCore.Host.Companion.CompanionOutboundResult(
                true, "frame", contactId ?? "victoria", mediaId, null));
    }

    private sealed class FakeAnimationTool : ITool
    {
        public bool WasCalled;
        public ToolDefinition Definition { get; } = new(
            Name: "play_animation",
            Description: "Plays an animation.",
            Parameters: JsonDocument.Parse("""{"type":"object","properties":{"name":{"type":"string"}}}""").RootElement.Clone());

        public Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
        {
            WasCalled = true;
            return Task.FromResult(new ToolResult(true, "animation played", null));
        }
    }

    private sealed class FakeMoveTool : ITool
    {
        public bool WasCalled;
        public ToolDefinition Definition { get; } = new(
            Name: "move_to",
            Description: "Moves the avatar.",
            Parameters: JsonDocument.Parse("""{"type":"object","properties":{"forward":{"type":"number"}}}""").RootElement.Clone());

        public Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
        {
            WasCalled = true;
            return Task.FromResult(new ToolResult(true, "moved", null));
        }
    }

    private sealed class RecordingUnrealVerbClient : IUnrealVerbClient
    {
        public bool IsConnectedOverride { get; set; } = true;
        public bool IsConnected => IsConnectedOverride;
        public string TargetUrl => "ws://test";
        public List<string> SpeakCalls { get; } = new();
        public List<string> PlayAnimationCalls { get; } = new();
        public List<object> LocoCalls { get; } = new();
        public List<object> LookCalls { get; } = new();

        public Task EnsureConnectedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> SetEmotionAsync(object emotionPayload, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> SpeakAsync(string text, CancellationToken cancellationToken = default)
        {
            SpeakCalls.Add(text);
            return Task.FromResult(IsConnected);
        }

        public Task<bool> SpeakAsync(object speakPayload, CancellationToken cancellationToken = default)
        {
            SpeakCalls.Add(speakPayload?.ToString() ?? "");
            return Task.FromResult(IsConnected);
        }
        public Task<bool> PlayAnimationAsync(string animationName, CancellationToken cancellationToken = default)
        {
            PlayAnimationCalls.Add(animationName);
            return Task.FromResult(true);
        }
        public Task<bool> LocoAsync(object locoPayload, CancellationToken cancellationToken = default)
        {
            LocoCalls.Add(locoPayload);
            return Task.FromResult(true);
        }
        public Task<bool> LookAsync(object lookPayload, CancellationToken cancellationToken = default)
        {
            LookCalls.Add(lookPayload);
            return Task.FromResult(true);
        }

        public Task<bool> MoveToAsync(object moveToPayload, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<bool> StopAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    /// <summary>
    /// Simulates barge-in / stop by interrupting the turn gate as soon as loco is entered.
    /// </summary>
    private sealed class InterruptOnLocoUnrealVerbClient : IUnrealVerbClient
    {
        private readonly SoulCore.Host.Loop.WorkTurnGate _turnGate;

        public InterruptOnLocoUnrealVerbClient(SoulCore.Host.Loop.WorkTurnGate turnGate) =>
            _turnGate = turnGate;

        public TaskCompletionSource LocoEntered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int LocoCompleted;
        public List<object> LocoCalls { get; } = new();

        public bool IsConnected => true;
        public string TargetUrl => "ws://test";

        public Task EnsureConnectedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<bool> SetEmotionAsync(object emotionPayload, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<bool> SpeakAsync(string text, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<bool> SpeakAsync(object speakPayload, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<bool> PlayAnimationAsync(string animationName, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<bool> LocoAsync(object locoPayload, CancellationToken cancellationToken = default)
        {
            LocoEntered.TrySetResult();
            _turnGate.Interrupt();
            cancellationToken.ThrowIfCancellationRequested();
            LocoCalls.Add(locoPayload);
            Interlocked.Increment(ref LocoCompleted);
            return Task.FromResult(true);
        }

        public Task<bool> LookAsync(object lookPayload, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<bool> MoveToAsync(object moveToPayload, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<bool> StopAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class ThrowingInferenceClient : IInferenceClient
    {
        public Task<string> CompleteAsync(
            string prompt,
            string? systemPreamble = null,
            CancellationToken cancellationToken = default,
            int? maxTokens = null)
            => throw new InvalidOperationException("model down");

        public Task<string> CompleteWithToolsAsync(
            IReadOnlyList<ChatMessage> messages,
            IReadOnlyList<ToolDefinition> tools,
            IToolRegistry registry,
            CancellationToken cancellationToken = default,
            ToolLoopOptions? loopOptions = null)
            => throw new InvalidOperationException("model down");
    }

    /// <summary>
    /// Mirrors SqliteMemoryStore/emotion path: throws when the request CT is already cancelled
    /// (QA-130 AC7 failure mode before TASK-156).
    /// </summary>
    private sealed class CtSensitiveEmotionState : IEmotionState
    {
        public Task<IReadOnlyDictionary<string, double>> GetAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyDictionary<string, double>>(
                new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase));
        }

        public Task SetAsync(IReadOnlyDictionary<string, double> components, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public Task<long> GetRevisionAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(1L);
        }
    }

    /// <summary>
    /// Cancels the request CTS during post-chat episodic write (after chat.done),
    /// simulating RequestAborted while authoring/side-effects still run.
    /// </summary>
    private sealed class AbortOnEpisodicWriteMemoryStore : IMemoryStore
    {
        private readonly CancellationTokenSource _requestCts;

        public AbortOnEpisodicWriteMemoryStore(CancellationTokenSource requestCts) => _requestCts = requestCts;

        public bool IsDatabaseOpen => true;
        public string DatabasePath => ":memory:";

        public Task<long> WriteEpisodicAsync(string text, string sourceLabel, CancellationToken cancellationToken = default)
        {
            _requestCts.Cancel();
            return Task.FromResult(1L);
        }

        public Task StoreEmbeddingAsync(long episodicId, float[] vector, string model, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public Task<IReadOnlyList<(long Id, string Content)>> ListEpisodicsMissingEmbeddingsAsync(int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<(long, string)>>(Array.Empty<(long, string)>());
        public Task<IReadOnlyList<string>> RecallSimilarAsync(float[] queryVector, int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyList<string>> RecallRecentAsync(int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyList<MemoryRecallLine>> RecallSimilarDatedAsync(float[] queryVector, int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<MemoryRecallLine>>(Array.Empty<MemoryRecallLine>());
        public Task<IReadOnlyList<MemoryRecallLine>> RecallRecentDatedAsync(int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<MemoryRecallLine>>(Array.Empty<MemoryRecallLine>());
    }

    private sealed class StubEmotionState : IEmotionState
    {
        public Task<IReadOnlyDictionary<string, double>> GetAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<string, double>>(new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase));
        public Task SetAsync(IReadOnlyDictionary<string, double> components, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public Task<long> GetRevisionAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(1L);
    }

    private sealed class ScriptedTranscript : IChatTranscriptStore
    {
        public List<ChatTranscriptMessage> Recent { get; } = new();

        public Task<long> AppendAsync(
            string conversationId,
            string role,
            string content,
            string? channel = null,
            string? frameId = null,
            string? mediaId = null,
            CancellationToken cancellationToken = default)
        {
            var row = new ChatTranscriptMessage(
                Recent.Count + 1,
                conversationId,
                role,
                content,
                "2026-10-26T08:30:00Z",
                channel,
                frameId,
                mediaId);
            Recent.Add(row);
            return Task.FromResult(row.Id);
        }

        public Task<IReadOnlyList<ChatTranscriptMessage>> GetSinceAsync(
            string conversationId,
            long afterId,
            int limit,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ChatTranscriptMessage>>(Array.Empty<ChatTranscriptMessage>());

        public Task<IReadOnlyList<ChatTranscriptMessage>> GetRecentAsync(
            string conversationId,
            int limit,
            CancellationToken cancellationToken = default)
        {
            var tail = Recent
                .Where(m => string.Equals(m.ConversationId, conversationId, StringComparison.Ordinal))
                .TakeLast(limit)
                .ToList();
            return Task.FromResult<IReadOnlyList<ChatTranscriptMessage>>(tail);
        }

        public Task<long> GetLatestCursorAsync(string conversationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Recent.Count == 0 ? 0 : Recent[^1].Id);
    }

    private sealed class StubMemoryStore : IMemoryStore
    {
        public bool IsDatabaseOpen => true;
        public string DatabasePath => ":memory:";
        public List<string> Written { get; } = new();

        public Task<long> WriteEpisodicAsync(string text, string sourceLabel, CancellationToken cancellationToken = default)
        {
            Written.Add(text);
            return Task.FromResult(1L);
        }
        public Task StoreEmbeddingAsync(long episodicId, float[] vector, string model, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public Task<IReadOnlyList<(long Id, string Content)>> ListEpisodicsMissingEmbeddingsAsync(int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<(long, string)>>(Array.Empty<(long, string)>());
        public Task<IReadOnlyList<string>> RecallSimilarAsync(float[] queryVector, int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyList<string>> RecallRecentAsync(int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyList<MemoryRecallLine>> RecallSimilarDatedAsync(float[] queryVector, int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<MemoryRecallLine>>(Array.Empty<MemoryRecallLine>());
        public Task<IReadOnlyList<MemoryRecallLine>> RecallRecentDatedAsync(int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<MemoryRecallLine>>(Array.Empty<MemoryRecallLine>());
    }

    private sealed class StubCharter : ICharter
    {
        public Task<IReadOnlyList<string>> GetAnchorsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyList<string>> GetAnchorsByKindAsync(string kind, bool? lockedOnly = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyList<CharterAnchorInfo>> ListAnchorDetailsAsync(
            string? kind = null, string? book = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<CharterAnchorInfo>>(Array.Empty<CharterAnchorInfo>());
        public Task<int> SeedAsync(IReadOnlyList<CharterAnchorSeed> seeds, CancellationToken cancellationToken = default)
            => Task.FromResult(0);
    }

    private sealed class StubSoulLoop : ISoulLoop
    {
        public bool IsEnabled => false;
        public string? LastWant => null;
        public Task TickAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>
    /// Minimal fake WebSocket that feeds a queue of inbound byte[] messages
    /// (one per ReceiveAsync call) and captures every outbound send. After
    /// the last inbound message it returns a Close result so RunAsync exits.
    /// </summary>
    private sealed class FakeWebSocket : WebSocket
    {
        private readonly Queue<byte[]> _inbound;
        private readonly List<string> _sent = new();
        private WebSocketState _state = WebSocketState.Open;

        public FakeWebSocket(IEnumerable<byte[]> inbound)
        {
            _inbound = new Queue<byte[]>(inbound);
        }

        public List<string> SentFrames => _sent;

        public override WebSocketState State => _state;
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override string SubProtocol => string.Empty;

        public override Task<WebSocketReceiveResult> ReceiveAsync(
            ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            if (_inbound.Count == 0)
            {
                // Stay Open until the server CloseAsync so in-flight chat.send can still reply.
                return Task.FromResult(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true));
            }

            var msg = _inbound.Dequeue();
            if (msg.Length == 0)
            {
                // Sentinel: signal close so RunAsync exits its receive loop.
                // Leave State Open — a real client close handshake does not drop the socket
                // until the server answers, and chat.send now finishes after this receive.
                return Task.FromResult(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true));
            }

            var count = Math.Min(msg.Length, buffer.Count);
            Buffer.BlockCopy(msg, 0, buffer.Array!, buffer.Offset, count);
            return Task.FromResult(new WebSocketReceiveResult(count, WebSocketMessageType.Text, endOfMessage: true));
        }

        public override Task SendAsync(
            ArraySegment<byte> buffer, WebSocketMessageType messageType,
            bool endOfMessage, CancellationToken cancellationToken)
        {
            _sent.Add(Encoding.UTF8.GetString(buffer.Array!, buffer.Offset, buffer.Count));
            return Task.CompletedTask;
        }

        public override Task CloseAsync(
            WebSocketCloseStatus closeStatus, string? closeStatusDescription,
            CancellationToken cancellationToken)
        {
            _state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(
            WebSocketCloseStatus closeStatus, string? closeStatusDescription,
            CancellationToken cancellationToken)
        {
            _state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override void Abort()
        {
            _state = WebSocketState.Aborted;
        }

        public override void Dispose() { }
    }
}
