using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SoulCore.Adapters.Ws;
using SoulCore.Config;
using SoulCore.Core;
using SoulCore.Core.Abstractions;
using SoulCore.Core.Safety;
using SoulCore.Host.Companion;
using SoulCore.Host.Inference;
using SoulCore.Host.Loop;
using SoulCore.Inference.Clients;
using SoulCore.Inference.Tooling;
using SoulCore.Inference.Presence;
using SoulCore.Inference.Tools.Desktop;
using SoulCore.Inference.Tools.Email;
using SoulCore.Inference.Tools.Body;
using SoulCore.Inference.Tools.ChiefArchitect;
using SoulCore.Inference.Tools.Trading;
using SoulCore.Inference.Tools.Workflow;
using SoulCore.Memory;
using SoulCore.Protocol;

namespace SoulCore.Host.Ws;

/// <summary>
/// Orchestrates <c>chat.send</c>: context build, inference (tool-loop or single-shot),
/// delta/done frames, episodic write, and post-chat effects delegation.
/// </summary>
public sealed class ChatSendHandler
{
    private readonly IInferenceClient _inference;
    private readonly IMemoryStore _memory;
    private readonly IEmbeddingClient _embeddings;
    private readonly IChatSessionHistoryStore _sessionHistory;
    private readonly IToolRegistry _toolRegistry;
    private readonly IChatContextBuilder _contextBuilder;
    private readonly EmotionSnapshotSender _emotionSnapshot;
    private readonly ChatPostEffectsHandler _postEffects;
    private readonly SpendMeter _spendMeter;
    private readonly ChatWsOptions _chatOptions;
    private readonly InferenceOptions _inferenceOptions;
    private readonly IToolsAccessSettings _toolsAccess;
    private readonly IPresenceActivityHub? _presenceActivity;
    private readonly IChatTranscriptStore? _transcript;
    private readonly IAssignedWorkStore? _assigned;
    private readonly IVictoriaTaskStore? _tasks;
    private readonly IOperatorConsentGate? _consent;
    private readonly WorkTurnGate? _turnGate;
    private readonly IInferenceLease? _lease;
    private readonly ILeisureSession? _leisure;
    private readonly VoiceCallHandler? _voiceCall;
    private readonly InferenceRuntimeSelection? _runtimeSelection;
    private readonly PrivateJournalKeeper? _journal;
    private readonly IVictoriaProjectBookStore? _projectBooks;
    private readonly IFocusBoard? _focus;
    private readonly HostBindOptions _host;
    private readonly ICompanionMediaService? _media;
    private readonly ILogger<ChatSendHandler> _logger;

    public ChatSendHandler(
        IInferenceClient inference,
        IMemoryStore memory,
        IEmbeddingClient embeddings,
        IChatSessionHistoryStore sessionHistory,
        IToolRegistry toolRegistry,
        IChatContextBuilder contextBuilder,
        EmotionSnapshotSender emotionSnapshot,
        ChatPostEffectsHandler postEffects,
        SpendMeter spendMeter,
        IOptions<ChatWsOptions> chatOptions,
        IOptions<InferenceOptions> inferenceOptions,
        IToolsAccessSettings toolsAccess,
        ILogger<ChatSendHandler> logger,
        IPresenceActivityHub? presenceActivity = null,
        IChatTranscriptStore? transcript = null,
        IAssignedWorkStore? assigned = null,
        WorkTurnGate? turnGate = null,
        IVictoriaTaskStore? tasks = null,
        IOperatorConsentGate? consent = null,
        IInferenceLease? lease = null,
        ILeisureSession? leisure = null,
        VoiceCallHandler? voiceCall = null,
        InferenceRuntimeSelection? runtimeSelection = null,
        PrivateJournalKeeper? journal = null,
        IVictoriaProjectBookStore? projectBooks = null,
        IFocusBoard? focus = null,
        IOptions<HostBindOptions>? host = null,
        ICompanionMediaService? media = null)
    {
        _inference = inference ?? throw new ArgumentNullException(nameof(inference));
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));
        _embeddings = embeddings ?? throw new ArgumentNullException(nameof(embeddings));
        _sessionHistory = sessionHistory ?? throw new ArgumentNullException(nameof(sessionHistory));
        _toolRegistry = toolRegistry ?? throw new ArgumentNullException(nameof(toolRegistry));
        _contextBuilder = contextBuilder ?? throw new ArgumentNullException(nameof(contextBuilder));
        _emotionSnapshot = emotionSnapshot ?? throw new ArgumentNullException(nameof(emotionSnapshot));
        _postEffects = postEffects ?? throw new ArgumentNullException(nameof(postEffects));
        _spendMeter = spendMeter ?? throw new ArgumentNullException(nameof(spendMeter));
        _chatOptions = chatOptions?.Value ?? throw new ArgumentNullException(nameof(chatOptions));
        _inferenceOptions = inferenceOptions?.Value ?? throw new ArgumentNullException(nameof(inferenceOptions));
        _toolsAccess = toolsAccess ?? throw new ArgumentNullException(nameof(toolsAccess));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _presenceActivity = presenceActivity;
        _transcript = transcript;
        _assigned = assigned;
        _turnGate = turnGate;
        _tasks = tasks;
        _consent = consent;
        _lease = lease;
        _leisure = leisure;
        _voiceCall = voiceCall;
        _runtimeSelection = runtimeSelection;
        _journal = journal;
        _projectBooks = projectBooks;
        _focus = focus;
        _host = host?.Value ?? new HostBindOptions();
        _media = media;
    }

    public async Task HandleAsync(
        WebSocket socket,
        SoulCoreFrame frame,
        Guid connectionSessionId,
        CancellationToken cancellationToken)
    {
        var images = ExtractAndPrepareImages(frame.Payload);
        var text = ExtractText(frame.Payload);
        if (string.IsNullOrWhiteSpace(text) && images.Count == 0)
        {
            await WsFrameSender.SendFrameAsync(
                socket,
                SoulCoreFrame.Create(
                    SoulCoreFrameTypes.Error,
                    new { code = "chat.empty", message = "chat.send payload.text or images required" },
                    id: frame.Id),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(text) && images.Count > 0)
            text = "Kayleigh attached an image. Look at it carefully and respond.";
        else if (images.Count > 0)
            text = text!.Trim() + "\n\n[Vision] Kayleigh attached an image — look at the pixels and respond.";

        var chatText = (text ?? string.Empty).Trim();
        if (chatText.Length == 0)
            chatText = "Kayleigh attached an image. Look at it carefully and respond.";

        var handsOff = WorkContinuation.IsHandsOff(chatText);

        // Abort R&R before waiting on the turn gate so leisure releases promptly
        // instead of forcing Kayleigh's chat to queue behind an APA/research pass.
        // A stop also cancels the desktop/tool pass already holding the gate.
        _lease?.Abort("human-chat");
        _leisure?.Clear();
        if (handsOff)
            _turnGate?.Interrupt();

        var holdGate = _turnGate is not null;
        if (holdGate)
            await _turnGate!.WaitAsync(cancellationToken).ConfigureAwait(false);
        using var workCts = _turnGate is null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _turnGate.WorkToken);
        var workCt = workCts.Token;
        try
        {
        // Re-assert after the wait in case a leisure tick raced the abort.
        _lease?.Abort("human-chat");
        _leisure?.Clear();

        _consent?.BeginTurn();
        _consent?.TryGrantFromUserText(chatText);
        await RememberAssignmentAsync(chatText, cancellationToken).ConfigureAwait(false);

        var quotedText = ExtractQuotedText(frame.Payload);
        var modelUserText = QuotedChatText.BuildUserText(chatText, quotedText);

        _presenceActivity?.NoteChat("user");

        var historySessionId = ResolveHistorySessionId(frame.Payload, connectionSessionId);

        await _emotionSnapshot.SendAsync(socket, frame.Id, cancellationToken).ConfigureAwait(false);

        var useToolLoop = _chatOptions.UseToolLoop && !handsOff;
        var continuityTask = LoadWakeContinuityAsync(historySessionId, chatText, cancellationToken);
        var contextTask = _contextBuilder.BuildAsync(
            modelUserText,
            useToolLoop,
            _toolsAccess.DesktopTargetWindowTitle,
            cancellationToken);
        await Task.WhenAll(continuityTask, contextTask).ConfigureAwait(false);

        var leftOff = await continuityTask.ConfigureAwait(false);
        var chatContext = await contextTask.ConfigureAwait(false);
        if (leftOff.Length > 0)
        {
            var preamble = chatContext.Preamble;
            if (leftOff.Contains("[Last lesson]", StringComparison.Ordinal)
                && preamble.StartsWith("[Last lesson]", StringComparison.Ordinal))
            {
                var identityAt = preamble.IndexOf("[Identity]", StringComparison.Ordinal);
                if (identityAt > 0)
                    preamble = preamble[identityAt..];
            }

            chatContext = chatContext with { Preamble = leftOff + preamble };
        }

        var spendSummary = _spendMeter.GetSummary();
        if (spendSummary.CapExceeded)
        {
            _logger.LogWarning(
                "Spend cap exceeded; refusing chat inference. cost={Cost}/{Cap} tokens={Tokens}/{TokenCap}",
                spendSummary.EstimatedCost,
                spendSummary.MonthlyCap,
                spendSummary.TotalTokens,
                spendSummary.MonthlyTokenCap);
            await WsFrameSender.SendFrameAsync(
                socket,
                SoulCoreFrame.Create(
                    SoulCoreFrameTypes.Error,
                    new
                    {
                        code = "chat.spend_cap",
                        message = "Monthly spend/token cap exceeded. Inference refused."
                    },
                    id: frame.Id),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        string reply = "";
        string provider = "ollama";
        var usedStub = false;
        var dispatchedToolNames = new HashSet<string>(StringComparer.Ordinal);
        var toolTrace = new List<ToolTraceEntry>();
        var deskCapture = new DeskTurnScreenshotCapture();
        var pausedForBudget = false;

        try
        {
            if (useToolLoop)
            {
                var passText = modelUserText;
                var extra = 0;
                while (true)
                {
                    _presenceActivity?.NoteTool("Thinking");
                    await PushActivityAsync(socket, frame.Id, "Thinking", "thinking", cancellationToken)
                        .ConfigureAwait(false);

                    var passTools = new HashSet<string>(StringComparer.Ordinal);
                    var passTrace = new List<ToolTraceEntry>();
                    // Attach images only on the first pass — follow-up nudges are text.
                    var passImages = extra == 0 ? images : null;
                    var loopResult = await CompleteChatWithToolsAsync(
                            passText,
                            chatContext.Preamble,
                            historySessionId,
                            passTools,
                            passTrace,
                            workCt,
                            async (toolName, ct) =>
                            {
                                var phrase = WorkContinuation.PhraseForTool(toolName);
                                _presenceActivity?.NoteTool(phrase);
                                await PushActivityAsync(socket, frame.Id, phrase, "working", ct)
                                    .ConfigureAwait(false);
                            },
                            passImages,
                            chatText,
                            deskCapture)
                        .ConfigureAwait(false);
                    reply = loopResult.Text;
                    provider = loopResult.Provider;
                    _consent?.TryGrantFromUserText(chatText);
                    foreach (var name in passTools)
                        dispatchedToolNames.Add(name);
                    toolTrace.AddRange(passTrace);

                    await RecordProjectWorkAsync(chatText, reply, passTools, workCt).ConfigureAwait(false);

                    var usedWorkTools = passTools.Any(WorkContinuation.IsWorkTool);
                    var keep = WorkContinuation.ShouldKeepGoing(chatText, reply, usedWorkTools);
                    if (!keep || extra >= WorkContinuation.MaxExtraPasses)
                    {
                        pausedForBudget = keep && extra >= WorkContinuation.MaxExtraPasses;
                        break;
                    }

                    await SendReplyAsync(
                            socket,
                            frame.Id,
                            WorkContinuation.VisibleText(reply, continuing: true),
                            provider,
                            usedStub: false,
                            continuing: true,
                            cancellationToken)
                        .ConfigureAwait(false);
                    extra++;
                    passText = WorkContinuation.Nudge;
                    _logger.LogInformation(
                        "Work continuation pass {Pass} after tools={Tools}",
                        extra,
                        string.Join(',', passTools));
                }
            }
            else
            {
                var result = await CompleteChatAsync(modelUserText, chatContext.Preamble, workCt)
                    .ConfigureAwait(false);
                reply = result.Text;
                provider = result.Provider;
                AppendPlainTurn(historySessionId, modelUserText, reply);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("Chat turn interrupted — Kayleigh sent a stop");
            return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Chat model path failed; stub={Stub} useToolLoop={UseToolLoop}", _chatOptions.StubWhenModelDown, useToolLoop);
            if (!_chatOptions.StubWhenModelDown)
            {
                await WsFrameSender.SendFrameAsync(
                    socket,
                    SoulCoreFrame.Create(
                        SoulCoreFrameTypes.Error,
                        new
                        {
                            code = "chat.model_down",
                            message = string.IsNullOrWhiteSpace(ex.Message)
                                ? "LLM unreachable (Ollama)."
                                : ex.Message
                        },
                        id: frame.Id),
                    cancellationToken).ConfigureAwait(false);
                return;
            }

            usedStub = true;
            provider = "stub";
            reply = BuildStubReply(chatText);
            AppendPlainTurn(historySessionId, modelUserText, reply);
        }

        await NoteAssignmentOutcomeAsync(reply, cancellationToken).ConfigureAwait(false);
        var stillOpen = _assigned?.RunningId is > 0
            && string.Equals(_assigned.Current?.Status, "in_progress", StringComparison.OrdinalIgnoreCase);
        var visible = WorkContinuation.VisibleText(reply, continuing: stillOpen);
        var llmDoneAt = DateTimeOffset.UtcNow;
        _logger.LogInformation(
            "VoicePath timing: llm_done frame={FrameId} chars={Chars}",
            frame.Id,
            reply.Length);

        var mediaId = await StoreDeskTurnScreenshotAsync(deskCapture, cancellationToken)
            .ConfigureAwait(false);
        await SendReplyAsync(
                socket,
                frame.Id,
                visible,
                provider,
                usedStub,
                continuing: stillOpen,
                cancellationToken,
                mediaId)
            .ConfigureAwait(false);

        if (stillOpen)
            _presenceActivity?.NoteTool(WorkContinuation.ActivityFor(_assigned!.Current!.Text));
        else if (pausedForBudget || WorkContinuation.HitToolCap(reply))
            _presenceActivity?.NoteTool(WorkContinuation.PausedActivity);
        else if (WorkContinuation.IsHandoff(reply) || WorkContinuation.IsUserStop(chatText)
                 || string.Equals(_assigned?.Current?.Status, "blocked", StringComparison.OrdinalIgnoreCase))
            _presenceActivity?.NoteTool(WorkContinuation.WaitingLine);
        else
            _presenceActivity?.NoteChat("assistant");

        var activityState = stillOpen ? "working" : pausedForBudget ? "paused" : "idle";
        var activityPhrase = _presenceActivity?.GetSnapshot().Phrase;
        if (!PresenceActivityHub.IsDoing(activityPhrase))
            activityPhrase = "";
        await PushActivityAsync(
                socket,
                frame.Id,
                activityPhrase ?? "",
                activityState,
                cancellationToken)
            .ConfigureAwait(false);

        // Speak as soon as the reply text exists — do not wait on episodic/journal/embed.
        var inCall = _voiceCall?.IsInCall(connectionSessionId) == true;
        var speakTask = SpeakReplyEarlyAsync(
            socket,
            frame.Id,
            chatText,
            reply,
            dispatchedToolNames,
            inCall,
            connectionSessionId,
            llmDoneAt,
            workCt);

        // Transcript ordering stays on the critical path so hydrate/backfill stays correct.
        await WriteTranscriptAfterChatAsync(
                historySessionId, chatText, reply, frame.Id, mediaId, cancellationToken)
            .ConfigureAwait(false);

        // Call non-speech effects stay on the serialized turn (workCt) so barge-in / stop /
        // Interrupt cannot leave an older loco/emotion running after WorkTurnGate releases.
        // Desk already applied full post-effects (including speak) inside SpeakReplyEarlyAsync.
        if (inCall)
        {
            try
            {
                workCt.ThrowIfCancellationRequested();
                await _postEffects.ApplyAsync(
                        chatText,
                        reply,
                        dispatchedToolNames,
                        workCt,
                        audibleSpeak: false)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (workCt.IsCancellationRequested)
            {
                _logger.LogInformation(
                    "Call post-effects skipped — turn interrupted or superseded (frame={FrameId})",
                    frame.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Call post-effects (emotion/loco) failed");
            }
        }

        if (!usedStub)
        {
            var bookkeepingUser = modelUserText;
            var bookkeepingReply = reply;
            var bookkeepingTools = toolTrace;
            _ = Task.Run(async () =>
            {
                try
                {
                    await WriteEpisodicAfterChatAsync(
                            bookkeepingUser,
                            bookkeepingReply,
                            bookkeepingTools,
                            CancellationToken.None)
                        .ConfigureAwait(false);
                    if (_journal is not null)
                    {
                        try
                        {
                            await _journal
                                .ConsiderExchangeAsync(bookkeepingUser, bookkeepingReply, CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Private journal pass failed (background)");
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Post-chat bookkeeping failed (background)");
                }
            }, CancellationToken.None);
        }

        try
        {
            await speakTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (workCt.IsCancellationRequested)
        {
            _logger.LogInformation("Early speak path cancelled (barge-in or turn interrupt)");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Early speak path failed");
        }
        }
        finally
        {
            if (holdGate)
                _turnGate!.Release();
        }
    }

    private static bool IsMaestroCourseTask(VictoriaTask row)
    {
        if (string.Equals(row.Surface, "maestro", StringComparison.OrdinalIgnoreCase))
            return true;
        var title = row.Title ?? string.Empty;
        if (title.Contains("BE102", StringComparison.OrdinalIgnoreCase)
            && !title.Contains("BE103", StringComparison.OrdinalIgnoreCase))
            return false;
        return title.Contains("BE103", StringComparison.OrdinalIgnoreCase)
               || title.Contains("Maestro", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsOpenCourseTask(VictoriaTask row)
    {
        var open = string.Equals(row.Status, "in_progress", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(row.Status, "todo", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(row.Status, "suspended", StringComparison.OrdinalIgnoreCase);
        return open && IsMaestroCourseTask(row);
    }

    private async Task RememberAssignmentAsync(string userText, CancellationToken cancellationToken)
    {
        if (_assigned is null)
            return;
        if (WorkContinuation.IsHandsOff(userText))
        {
            var reason = WorkContinuation.IsCourseClosed(userText)
                ? "Course is finished. No classwork until the next course opens."
                : "Stopped by Kayleigh.";
            var running = _assigned.RunningId;
            if (_tasks is not null)
            {
                if (WorkContinuation.IsUserStop(userText) && running is { } rid)
                    await _tasks.SuspendAsync(rid, reason, cancellationToken).ConfigureAwait(false);

                if (WorkContinuation.IsCourseClosed(userText))
                {
                    var courseRows = await _tasks.ListAsync(null, cancellationToken).ConfigureAwait(false);
                    foreach (var row in courseRows)
                    {
                        if (!IsOpenCourseTask(row))
                            continue;
                        await _tasks.SuspendAsync(row.Id, reason, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            if (WorkContinuation.IsUserStop(userText))
            {
                _assigned.Clear();
            }
            else if (running is { } id && _tasks is not null)
            {
                var current = await _tasks.GetAsync(id, cancellationToken).ConfigureAwait(false);
                if (current is null
                    || !string.Equals(current.Status, "in_progress", StringComparison.OrdinalIgnoreCase))
                    _assigned.Clear();
            }

            return;
        }

        var lessonWork = WorkContinuation.IsLessonWork(userText);
        if ((!WorkContinuation.IsGreenLight(userText) && !lessonWork) || _tasks is null)
            return;

        var rows = await _tasks.ListAsync(null, cancellationToken).ConfigureAwait(false);
        if (!lessonWork)
            rows = rows.Where(t => !IsOpenCourseTask(t) && !IsMaestroCourseTask(t)).ToList();
        var next = WorkContinuation.NextOpenTask(rows);
        if (next is null)
        {
            if (!lessonWork)
                return;

            var created = await _tasks.CreateAsync(
                    "Do the open BE103 Maestro lesson",
                    userText.Trim(),
                    "high",
                    "maestro",
                    ready: true,
                    status: "in_progress",
                    notes: null,
                    cancellationToken)
                .ConfigureAwait(false);
            next = await _tasks.GetAsync(created, cancellationToken).ConfigureAwait(false);
            if (next is null)
                return;
        }

        if (!string.Equals(next.Status, "in_progress", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(next.Status, "suspended", StringComparison.OrdinalIgnoreCase))
                await _tasks.ReleaseAsync(next.Id, cancellationToken).ConfigureAwait(false);
            await _tasks.UpdateStatusAsync(next.Id, "in_progress", cancellationToken).ConfigureAwait(false);
            next = await _tasks.GetAsync(next.Id, cancellationToken).ConfigureAwait(false) ?? next;
        }

        _assigned.Project(next);
    }

    private async Task NoteAssignmentOutcomeAsync(string reply, CancellationToken cancellationToken)
    {
        if (_assigned?.RunningId is not { } id || _tasks is null)
            return;
        if (!WorkContinuation.NeedsKayleigh(reply))
            return;
        await _tasks.UpdateStatusAsync(id, "blocked", cancellationToken).ConfigureAwait(false);
        _assigned.Clear();
    }

    /// <summary>
    /// PROP-3 Wave 1: append the turn to the durable transcript so other clients can backfill it.
    /// </summary>
    /// <remarks>
    /// Stub replies are recorded, unlike the episodic write above, and the difference is
    /// deliberate: the transcript reproduces the conversation the operator actually saw on
    /// screen, while episodic memory is what Victoria genuinely experienced. Dropping stubs here
    /// would hydrate a thread of user messages with no answers.
    /// <para>
    /// Best-effort — a transcript failure must never fail a chat turn the operator already has.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Starts desk or Call TTS as soon as the reply text exists. Desk speak goes through
    /// <see cref="ChatPostEffectsHandler"/> with audible speak (and emotion/loco) on this path;
    /// Call uses the stream path, with non-speak post-effects awaited on the turn under
    /// <c>workCt</c> so interrupt/barge-in can skip them before <see cref="WorkTurnGate"/> releases.
    /// </summary>
    private async Task SpeakReplyEarlyAsync(
        WebSocket socket,
        string? correlationId,
        string chatText,
        string reply,
        IReadOnlySet<string> dispatchedToolNames,
        bool inCall,
        Guid connectionSessionId,
        DateTimeOffset llmDoneAt,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reply))
            return;

        if (inCall && _voiceCall is not null)
        {
            try
            {
                _logger.LogInformation(
                    "VoicePath timing: tts_start mode=call frame={FrameId} since_llm_ms={Ms}",
                    correlationId,
                    (DateTimeOffset.UtcNow - llmDoneAt).TotalMilliseconds);
                await _voiceCall
                    .StreamReplyAsync(socket, correlationId, reply, connectionSessionId, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Call TTS stream failed");
            }

            return;
        }

        try
        {
            _logger.LogInformation(
                "VoicePath timing: tts_start mode=desk frame={FrameId} since_llm_ms={Ms}",
                correlationId,
                (DateTimeOffset.UtcNow - llmDoneAt).TotalMilliseconds);
            await _postEffects.ApplyAsync(
                    chatText,
                    reply,
                    dispatchedToolNames,
                    cancellationToken,
                    audibleSpeak: true)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Desk TTS / post-effects speak failed");
        }
    }

    private async Task WriteTranscriptAfterChatAsync(
        string conversationId,
        string userText,
        string reply,
        string? frameId,
        string? mediaId,
        CancellationToken cancellationToken)
    {
        if (_transcript is null)
            return;

        try
        {
            // The assistant row carries the chat.done frame id so a client can recognise a
            // hydrated row as one it already rendered live. The user row needs a distinct id
            // because both frames share one inbound id and frame_id is unique.
            var assistantFrameId = string.IsNullOrWhiteSpace(frameId) ? null : frameId;
            var userFrameId = assistantFrameId is null ? null : assistantFrameId + ":user";

            await _transcript
                .AppendAsync(conversationId, "user", userText, "desk", userFrameId, null, cancellationToken)
                .ConfigureAwait(false);
            await _transcript
                .AppendAsync(conversationId, "assistant", reply, "desk", assistantFrameId, mediaId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Durable transcript append failed for conversation {ConversationId}", conversationId);
        }
    }

    /// <summary>How far back a classwork turn may scan the durable transcript for the last lesson.</summary>
    private const int LessonTranscriptLookback = 800;

    /// <summary>
    /// After a restart the in-memory thread is empty. Replay the durable transcript into it,
    /// and quote the latest exchange so "continue" has a place to continue from.
    /// </summary>
    private async Task<string> LoadWakeContinuityAsync(
        string historySessionId,
        string userText,
        CancellationToken cancellationToken)
    {
        if (_transcript is null || string.IsNullOrWhiteSpace(historySessionId))
            return string.Empty;

        try
        {
            var limit = _chatOptions.MaxSessionHistoryMessages;
            if (limit < 2)
                limit = 240;

            var classwork = WorkContinuation.IsLessonWork(userText);
            var fetchLimit = classwork ? Math.Max(limit, LessonTranscriptLookback) : limit;
            var lookback = await _transcript
                .GetRecentAsync(historySessionId, fetchLimit, cancellationToken)
                .ConfigureAwait(false);
            var recent = TailOldestFirst(lookback, limit);

            if (_sessionHistory.GetMessages(historySessionId).Count == 0)
            {
                var seeded = new List<ChatMessage>(recent.Count);
                foreach (var row in recent)
                {
                    if (!IsDialogueRole(row.Role) || string.IsNullOrWhiteSpace(row.Content))
                        continue;
                    seeded.Add(new ChatMessage
                    {
                        Role = row.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase)
                            ? "assistant"
                            : "user",
                        Content = row.Content
                    });
                }

                if (seeded.Count > 0)
                {
                    _sessionHistory.AppendTurn(historySessionId, seeded);
                    _logger.LogInformation(
                        "Woke session {SessionId} from transcript ({Count} messages)",
                        historySessionId,
                        seeded.Count);
                }
            }

            var lines = new List<WakeContinuity.ExchangeLine>(recent.Count);
            foreach (var row in recent)
                lines.Add(new WakeContinuity.ExchangeLine(row.Role, row.Content, row.OccurredAt));
            var leftOff = WakeContinuity.BuildLeftOffBlock(
                lines,
                DateTimeOffset.UtcNow,
                NowClock.ResolveTimeZone(_host.TimeZoneId));

            if (!classwork)
                return leftOff;

            var lessonLines = new List<WakeContinuity.ExchangeLine>(lookback.Count);
            foreach (var row in lookback)
                lessonLines.Add(new WakeContinuity.ExchangeLine(row.Role, row.Content, row.OccurredAt));
            var lastLesson = WakeContinuity.BuildLastLessonBlock(
                lessonLines,
                WorkContinuation.LooksLikeCurrentLessonThread);
            if (lastLesson.Length == 0)
                return leftOff;
            return lastLesson + leftOff;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Wake continuity load failed for session {SessionId}", historySessionId);
            return string.Empty;
        }
    }

    private static bool IsDialogueRole(string? role) =>
        role is not null
        && (role.Equals("user", StringComparison.OrdinalIgnoreCase)
            || role.Equals("assistant", StringComparison.OrdinalIgnoreCase));

    /// <summary>Newest <paramref name="limit"/> rows from an oldest-first transcript page.</summary>
    private static IReadOnlyList<ChatTranscriptMessage> TailOldestFirst(
        IReadOnlyList<ChatTranscriptMessage> rows,
        int limit)
    {
        if (rows.Count <= limit)
            return rows;
        var tail = new List<ChatTranscriptMessage>(limit);
        for (var i = rows.Count - limit; i < rows.Count; i++)
            tail.Add(rows[i]);
        return tail;
    }

    private async Task WriteEpisodicAfterChatAsync(
        string modelUserText,
        string reply,
        IReadOnlyList<ToolTraceEntry> toolTrace,
        CancellationToken cancellationToken)
    {
        try
        {
            var episode = EpisodicMemoryPrompt.BuildFactualRecord(
                modelUserText,
                reply,
                toolTrace.Select(static t => t.Name));
            var episodicId = await _memory
                .WriteEpisodicAsync(episode, "chat", cancellationToken)
                .ConfigureAwait(false);

            try
            {
                _focus?.Note(modelUserText, reply, DateTimeOffset.UtcNow);
            }
            catch (Exception focusEx)
            {
                _logger.LogDebug(focusEx, "Focus board note failed");
            }

            if (_embeddings.IsEnabled)
            {
                try
                {
                    var vector = await _embeddings
                        .EmbedAsync(episode, cancellationToken)
                        .ConfigureAwait(false);
                    if (vector.Length > 0)
                    {
                        await _memory
                            .StoreEmbeddingAsync(
                                episodicId,
                                vector,
                                _embeddings.Model,
                                cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
                catch (Exception embedEx)
                {
                    _logger.LogDebug(
                        embedEx,
                        "Post-chat embedding store failed (episodic row {Id} kept)",
                        episodicId);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Episodic write after chat failed (reply already sent)");
        }
    }

    private async Task<ChatCompletionResult> CompleteChatAsync(
        string text,
        string contextPreamble,
        CancellationToken cancellationToken)
    {
        if (!_inferenceOptions.Enabled)
        {
            throw new InvalidOperationException(
                "No LLM client enabled (Inference:Enabled). Refusing stub-as-success.");
        }

        Exception? lastError = null;

        try
        {
            var inferenceReply = await _inference
                .CompleteAsync(text, contextPreamble, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(inferenceReply))
            {
                RecordSpend("ollama", text, contextPreamble, inferenceReply);
                return new ChatCompletionResult(inferenceReply.Trim(), "ollama");
            }
        }
        catch (Exception ex)
        {
            lastError = ex;
            _logger.LogDebug(ex, "Ollama inference failed");
        }

        throw lastError ?? new InvalidOperationException(
            "LLM returned empty reply from Ollama.");
    }

    private async Task<ChatCompletionResult> CompleteChatWithToolsAsync(
        string text,
        string contextPreamble,
        string historySessionId,
        HashSet<string> dispatchedToolNames,
        List<ToolTraceEntry> toolTrace,
        CancellationToken cancellationToken,
        Func<string, CancellationToken, Task>? beforeTool = null,
        IReadOnlyList<string>? images = null,
        string? forceFromText = null,
        DeskTurnScreenshotCapture? deskCapture = null)
    {
        if (!_inferenceOptions.Enabled)
        {
            throw new InvalidOperationException(
                "No LLM client enabled (Inference:Enabled). Refusing stub-as-success.");
        }

        var prior = _sessionHistory.GetMessages(historySessionId);
        var messages = new List<ChatMessage>(2 + prior.Count);
        if (!string.IsNullOrWhiteSpace(contextPreamble))
            messages.Add(new ChatMessage { Role = "system", Content = contextPreamble.Trim() });
        messages.AddRange(prior);
        messages.Add(new ChatMessage
        {
            Role = "user",
            Content = text,
            Images = images is { Count: > 0 } ? images : null
        });

        _logger.LogDebug(
            "Chat tool-loop history: session={SessionId} priorMessages={PriorCount} images={ImageCount}",
            historySessionId,
            prior.Count,
            images?.Count ?? 0);

        var tools = LeisureTools.ForChatSurface(_toolRegistry.GetDefinitions());
        var trackingRegistry = new TrackingToolRegistry(
            _toolRegistry, dispatchedToolNames, toolTrace, beforeTool, deskCapture);

        Exception? lastError = null;
        string? replyText = null;
        string? provider = null;

        ToolLoopOptions? ollamaLoopOptions = ApplyRuntimeModel(ResolveForcedTool(forceFromText ?? text));

        if (replyText is null && _inferenceOptions.Enabled)
        {
            try
            {
                var reply = await _inference
                    .CompleteWithToolsAsync(messages, tools, trackingRegistry, cancellationToken, ollamaLoopOptions)
                    .ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(reply))
                {
                    replyText = reply.Trim();
                    provider = "ollama";
                    RecordSpend("ollama", text, contextPreamble, replyText);
                }
            }
            catch (Exception ex)
            {
                lastError = ex;
                _logger.LogDebug(ex, "Ollama tool-loop failed");
            }
        }

        if (replyText is null || provider is null)
        {
            // Tools already ran — do not throw empty and force Kayleigh to Continue.
            // Synthesize a continue line so WorkContinuation can keep the pass going.
            if (toolTrace.Count > 0)
            {
                replyText = WorkContinuation.EmptyAfterToolsLine;
                provider = "ollama";
                _logger.LogWarning(
                    "Ollama tool-loop returned empty after {ToolCount} tool(s); synthesizing continue line.",
                    toolTrace.Count);
            }
            else
            {
                var intentText = forceFromText ?? text;
                if (WorkContinuation.IsLessonWork(intentText) || WorkContinuation.IsMailCleanup(intentText))
                {
                    replyText = WorkContinuation.EmptyAfterToolsLine;
                    provider = "ollama";
                    _logger.LogWarning(
                        lastError,
                        "Ollama tool-loop returned empty with no tools on assigned lesson/mail work; synthesizing continue line.");
                }
                else
                {
                    // Prefer a typed empty line over chat.model_down for blank model text.
                    replyText = OllamaInferenceClient.EmptyNoToolsMarker;
                    provider = "ollama";
                    _logger.LogWarning(
                        lastError,
                        "Ollama tool-loop returned empty with no tools; synthesizing no-tools line.");
                }
            }
        }

        AppendToolLoopTurn(historySessionId, text, toolTrace, replyText);

        return new ChatCompletionResult(replyText, provider);
    }

    /// <summary>
    /// PROP-22.2: prefer the operator's live model selection (Presence Settings) over
    /// <see cref="InferenceOptions.Model"/> for normal chat. Leisure model is unaffected
    /// (it uses its own <c>ModelOverride</c> path in LeisureRunner).
    /// </summary>
    private ToolLoopOptions? ApplyRuntimeModel(ToolLoopOptions? loop)
    {
        var overrideModel = _runtimeSelection?.ModelOverride;
        if (string.IsNullOrWhiteSpace(overrideModel))
            return loop;
        return new ToolLoopOptions
        {
            ForceToolName = loop?.ForceToolName,
            ModelOverride = loop?.ModelOverride is { Length: > 0 } existing ? existing : overrideModel
        };
    }

    private ToolLoopOptions? ResolveForcedTool(string text)
    {
        if (Mt4ToolIntent.TryMatch(text, out var mt4Intent))
        {
            _logger.LogInformation(
                "MT4 NL intent matched: intent={Intent} forceTool={Tool}",
                mt4Intent.Intent, mt4Intent.ToolName);
            return new ToolLoopOptions { ForceToolName = mt4Intent.ToolName };
        }

        if (EmailToolIntent.TryMatch(text, out var emailIntent))
        {
            _logger.LogInformation(
                "Email NL intent matched: intent={Intent} forceTool={Tool} account={Account}",
                emailIntent.Intent, emailIntent.ToolName, emailIntent.AccountId ?? "-");
            return new ToolLoopOptions { ForceToolName = emailIntent.ToolName };
        }

        if (ChiefArchitectToolIntent.TryMatch(text, out var caIntent))
        {
            _logger.LogInformation(
                "ChiefArchitect NL intent matched: intent={Intent} forceTool={Tool}",
                caIntent.Intent, caIntent.ToolName);
            return new ToolLoopOptions { ForceToolName = caIntent.ToolName };
        }

        if (DesktopToolIntent.TryMatch(text, _toolsAccess.BrowserBackend, out var desktopIntent))
        {
            _logger.LogInformation(
                "Desktop NL intent matched: intent={Intent} forceTool={Tool} browserBackend={Backend}",
                desktopIntent.Intent, desktopIntent.ToolName, _toolsAccess.BrowserBackend);
            return new ToolLoopOptions { ForceToolName = desktopIntent.ToolName };
        }

        if (HomeBodyToolIntent.TryMatch(text, out var homeIntent))
        {
            _logger.LogInformation(
                "HomeBody NL intent matched: intent={Intent} forceTool={Tool}",
                homeIntent.Intent, homeIntent.ToolName);
            return new ToolLoopOptions { ForceToolName = homeIntent.ToolName };
        }

        if (WorkflowToolIntent.TryMatch(text, out var intent))
        {
            _logger.LogInformation(
                "Workflow NL intent matched: intent={Intent} forceTool={Tool}",
                intent.Intent, intent.ToolName);
            return new ToolLoopOptions { ForceToolName = intent.ToolName };
        }

        return null;
    }

    private void RecordSpend(string provider, string prompt, string? systemPreamble, string reply)
    {
        try
        {
            var inputChars = (prompt?.Length ?? 0) + (systemPreamble?.Length ?? 0);
            var outputChars = reply?.Length ?? 0;
            _spendMeter.RecordUsage(provider, EstimateTokens(inputChars), EstimateTokens(outputChars));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "SpendMeter.RecordUsage failed for provider {Provider}", provider);
        }
    }

    private static long EstimateTokens(int charCount) =>
        charCount <= 0 ? 0 : (long)Math.Ceiling(charCount / 4.0);

    private const int HistoryToolChars = 8000;

    private static string ClipHistoryTool(string? content)
    {
        if (string.IsNullOrEmpty(content) || content.Length <= HistoryToolChars)
            return content ?? string.Empty;
        return content[..HistoryToolChars] + "\n…[tool result clipped in later turns; it was used on the turn it ran]";
    }

    /// <summary>
    /// Copies a project-work pass into that work's book. The chat reply is left intact.
    /// </summary>
    private async Task RecordProjectWorkAsync(
        string userText,
        string reply,
        IEnumerable<string> toolNames,
        CancellationToken cancellationToken)
    {
        if (_projectBooks is null)
            return;

        var names = toolNames as IReadOnlyCollection<string> ?? toolNames.ToList();
        var usedWorkTools = names.Any(WorkContinuation.IsWorkTool);
        var assignmentOpen = _assigned?.RunningId is > 0;
        if (!ProjectBook.ShouldRecord(reply, ProjectBook.IsProjectWork(usedWorkTools, assignmentOpen)))
            return;

        var assignment = assignmentOpen ? _assigned?.Current?.Text : null;
        var title = ProjectBook.TitleFor(assignment, userText);
        var tools = string.Join(", ", names.Where(WorkContinuation.IsWorkTool).Distinct(StringComparer.Ordinal));
        try
        {
            var entry = await _projectBooks.AppendAsync(title, assignment, reply, tools, cancellationToken)
                .ConfigureAwait(false);
            _logger.LogInformation(
                "Kept project-book entry {EntryId} under {Title}",
                entry.Id,
                title);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not keep the project-book entry; the chat reply is unchanged");
        }
    }

    private void AppendPlainTurn(string historySessionId, string userText, string assistantText)
    {
        _sessionHistory.AppendTurn(
            historySessionId,
            new[]
            {
                new ChatMessage { Role = "user", Content = userText },
                new ChatMessage { Role = "assistant", Content = assistantText }
            });
    }

    private void AppendToolLoopTurn(
        string historySessionId,
        string userText,
        IReadOnlyList<ToolTraceEntry> toolTrace,
        string assistantText)
    {
        var turn = new List<ChatMessage>(2 + toolTrace.Count * 2);
        turn.Add(new ChatMessage { Role = "user", Content = userText });

        if (toolTrace.Count > 0)
        {
            var calls = new List<ChatToolCall>(toolTrace.Count);
            foreach (var t in toolTrace)
            {
                calls.Add(new ChatToolCall
                {
                    Function = new ChatFunctionCall
                    {
                        Name = t.Name,
                        Arguments = t.Arguments
                    }
                });
            }

            turn.Add(new ChatMessage
            {
                Role = "assistant",
                Content = string.Empty,
                ToolCalls = calls
            });

            foreach (var t in toolTrace)
            {
                turn.Add(new ChatMessage
                {
                    Role = "tool",
                    Name = t.Name,
                    Content = ClipHistoryTool(t.Content)
                });
            }
        }

        turn.Add(new ChatMessage { Role = "assistant", Content = assistantText });
        _sessionHistory.AppendTurn(historySessionId, turn);
    }

    private static string ResolveHistorySessionId(JsonElement? payload, Guid connectionSessionId)
    {
        var client = ExtractSessionId(payload);
        if (!string.IsNullOrWhiteSpace(client))
            return client.Trim();
        return "ws:" + connectionSessionId.ToString("N");
    }

    private static string? ExtractSessionId(JsonElement? payload)
    {
        if (payload is null || payload.Value.ValueKind != JsonValueKind.Object)
            return null;
        if (payload.Value.TryGetProperty("sessionId", out var sid) && sid.ValueKind == JsonValueKind.String)
            return sid.GetString();
        return null;
    }

    private static string? ExtractText(JsonElement? payload)
    {
        if (payload is null || payload.Value.ValueKind != JsonValueKind.Object)
            return null;
        if (payload.Value.TryGetProperty("text", out var textProp) && textProp.ValueKind == JsonValueKind.String)
            return textProp.GetString();
        return null;
    }

    /// <summary>
    /// Read <c>images[]</c> base64 from chat.send and JPEG-compress for Ollama vision.
    /// </summary>
    private static IReadOnlyList<string> ExtractAndPrepareImages(JsonElement? payload)
    {
        if (payload is null || payload.Value.ValueKind != JsonValueKind.Object)
            return Array.Empty<string>();
        if (!payload.Value.TryGetProperty("images", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();

        var list = new List<string>(Math.Min(4, arr.GetArrayLength()));
        foreach (var el in arr.EnumerateArray())
        {
            if (list.Count >= 4)
                break;
            if (el.ValueKind != JsonValueKind.String)
                continue;
            var prepared = ToolImagePayload.TryPrepareChatAttachBase64(el.GetString());
            if (!string.IsNullOrWhiteSpace(prepared))
                list.Add(prepared);
        }

        return list;
    }

    private static string? ExtractQuotedText(JsonElement? payload)
    {
        if (payload is null || payload.Value.ValueKind != JsonValueKind.Object)
            return null;
        if (!payload.Value.TryGetProperty("quotedText", out var q) || q.ValueKind != JsonValueKind.String)
            return null;
        return QuotedChatText.NormalizeQuoted(q.GetString());
    }

    private static string BuildStubReply(string text)
    {
        var preview = text.Length <= 80 ? text : text[..80] + "…";
        return $"[stub] SoulCore received: {preview}";
    }

    private async Task PushActivityAsync(
        WebSocket socket,
        string? correlationId,
        string phrase,
        string state,
        CancellationToken cancellationToken)
    {
        try
        {
            await WsFrameSender.SendFrameAsync(
                socket,
                SoulCoreFrame.Create(
                    SoulCoreFrameTypes.PresenceStatus,
                    new { alive = true, warm = true, phase = 1, activity = phrase, state },
                    id: correlationId),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "presence activity push failed");
        }
    }

    private async Task<string?> StoreDeskTurnScreenshotAsync(
        DeskTurnScreenshotCapture capture,
        CancellationToken cancellationToken)
    {
        if (_media is null || capture.LatestBytes is not { Length: > 0 } bytes)
            return null;

        try
        {
            var contentType = capture.ContentType;
            if (bytes.Length > CompanionMediaService.MaxInboundImageBytes)
            {
                var prepared = ToolImagePayload.TryPrepareVisionImage(bytes);
                if (prepared is null || prepared.Value.Jpeg.Length == 0)
                    return null;
                bytes = prepared.Value.Jpeg;
                contentType = "image/jpeg";
            }

            var asset = await _media
                .StoreInboundAsync(bytes, contentType, contactId: null, cancellationToken)
                .ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(asset.MediaId) ? null : asset.MediaId;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Desk screenshot media store failed");
            return null;
        }
    }

    private static async Task SendReplyAsync(
        WebSocket socket,
        string? correlationId,
        string reply,
        string provider,
        bool usedStub,
        bool continuing,
        CancellationToken cancellationToken,
        string? mediaId = null)
    {
        // PROP-21: chat shows tag-stripped text; TTS keeps Soniox audio tags via post-effects / Call stream.
        var display = SoulCore.Host.Voice.SonioxSpeechText.StripAudioTagsForDisplay(reply);
        var hasMedia = !string.IsNullOrWhiteSpace(mediaId);
        foreach (var partial in ChunkReply(display))
        {
            await WsFrameSender.SendFrameAsync(
                socket,
                SoulCoreFrame.Create(
                    SoulCoreFrameTypes.ChatDelta,
                    new { text = partial, stub = usedStub, provider, continuing },
                    id: correlationId),
                cancellationToken).ConfigureAwait(false);
        }

        object donePayload = hasMedia
            ? new
            {
                text = display,
                stub = usedStub,
                provider,
                continuing,
                speakText = reply,
                hasMedia = true,
                mediaId
            }
            : new { text = display, stub = usedStub, provider, continuing, speakText = reply };

        await WsFrameSender.SendFrameAsync(
            socket,
            SoulCoreFrame.Create(
                SoulCoreFrameTypes.ChatDone,
                donePayload,
                id: correlationId),
            cancellationToken).ConfigureAwait(false);
    }

    private static IEnumerable<string> ChunkReply(string reply)
    {
        if (string.IsNullOrEmpty(reply))
        {
            yield return string.Empty;
            yield break;
        }

        const int chunkSize = 48;
        if (reply.Length <= chunkSize)
        {
            yield return reply;
            yield break;
        }

        for (var i = chunkSize; i < reply.Length; i += chunkSize)
            yield return reply[..i];

        yield return reply;
    }

    private sealed record ChatCompletionResult(string Text, string Provider);

    internal sealed record ToolTraceEntry(string Name, JsonElement? Arguments, string? Content);

    /// <summary>Latest successful desk capture from the current chat turn.</summary>
    internal sealed class DeskTurnScreenshotCapture
    {
        public byte[]? LatestBytes { get; private set; }
        public string ContentType { get; private set; } = "image/png";

        public void Note(string? toolName, ToolResult result)
        {
            if (!result.Success || string.IsNullOrWhiteSpace(toolName) || !ToolImagePayload.IsVisionCaptureTool(toolName))
                return;

            var bytes = ToolImagePayload.TryReadImageBytes(result.Data);
            if (bytes is null || bytes.Length == 0)
                return;

            LatestBytes = bytes;
            ContentType = SmsMmsImageSanitizer.LooksLikeJpeg(bytes) ? "image/jpeg" : "image/png";
        }
    }

    private sealed class TrackingToolRegistry : IToolRegistry
    {
        private readonly IToolRegistry _inner;
        private readonly HashSet<string> _dispatched;
        private readonly List<ToolTraceEntry> _trace;

        private readonly Func<string, CancellationToken, Task>? _beforeTool;
        private readonly DeskTurnScreenshotCapture? _deskCapture;

        public TrackingToolRegistry(
            IToolRegistry inner,
            HashSet<string> dispatched,
            List<ToolTraceEntry> trace,
            Func<string, CancellationToken, Task>? beforeTool = null,
            DeskTurnScreenshotCapture? deskCapture = null)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _dispatched = dispatched ?? throw new ArgumentNullException(nameof(dispatched));
            _trace = trace ?? throw new ArgumentNullException(nameof(trace));
            _beforeTool = beforeTool;
            _deskCapture = deskCapture;
        }

        public IReadOnlyList<ToolDefinition> GetDefinitions() => _inner.GetDefinitions();

        public async Task<ToolResult> ExecuteAsync(string name, JsonElement args, CancellationToken ct = default)
        {
            if (!string.IsNullOrWhiteSpace(name))
                _dispatched.Add(name);

            if (_beforeTool is not null && !string.IsNullOrWhiteSpace(name))
                await _beforeTool(name, ct).ConfigureAwait(false);

            var result = await _inner.ExecuteAsync(name, args, ct).ConfigureAwait(false);
            _deskCapture?.Note(name, result);

            JsonElement? clonedArgs = null;
            if (args.ValueKind is not JsonValueKind.Undefined and not JsonValueKind.Null)
                clonedArgs = args.Clone();

            _trace.Add(new ToolTraceEntry(
                name ?? string.Empty,
                clonedArgs,
                result.Content));

            return result;
        }
    }
}
