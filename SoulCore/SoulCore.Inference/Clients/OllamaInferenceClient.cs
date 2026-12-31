using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SoulCore.Config;
using SoulCore.Inference.Tools.Desktop;
using SoulCore.Inference.Tools.Workflow;

namespace SoulCore.Inference.Clients;

/// <summary>
/// Ollama HTTP client (quarry default <c>http://127.0.0.1:11434</c>).
/// </summary>
/// <remarks>
/// <para>
/// Two inference paths:
/// <list type="bullet">
/// <item><see cref="CompleteAsync"/> — single-shot <c>/api/generate</c>, text-only fallback for non-tool chat.</item>
/// <item><see cref="CompleteWithToolsAsync"/> — agent loop over <c>/api/chat</c> with <c>tools[]</c>, <c>tool_calls</c> parsing, dispatch via <see cref="IToolRegistry"/>, and re-prompting (capped at <see cref="InferenceOptions.MaxToolIterations"/>).</item>
/// </list>
/// </para>
/// <para>
/// <see cref="IToolRegistry"/> is optional at construction — passing <c>null</c> keeps the single-shot path working for callers that never use the tool-loop (and for existing tests). The loop itself requires a non-null registry; passing <c>null</c> to <see cref="CompleteWithToolsAsync"/> throws at call time.
/// </para>
/// <para>
/// ISSUE-20260726-001 fallback: <see cref="CompleteWithToolsAsync"/> also
/// attempts to recover tool calls that the <c>qwen2.5</c> family sometimes
/// leaks as bare JSON in <c>message.content</c> (with <c>tool_calls: null</c>
/// — ollama #13968, #12174). When <c>tool_calls</c> is null/empty and tools
/// are advertised, the loop parses <c>message.content</c> as a JSON object
/// matching <c>{ "name":"...", "arguments":{...} }</c> and dispatches it as a
/// tool call when <c>name</c> matches a registered tool. Mirrors the Hermes
/// fallback in <c>HermesHttpClient.TryRecoverToolCallsFromContent</c> (BED-127).
/// </para>
/// </remarks>
public sealed class OllamaInferenceClient : IInferenceClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Marker returned when the agent loop hits <see cref="InferenceOptions.MaxToolIterations"/>
    /// and the model's final turn emitted only <c>tool_calls</c> (no assistant text).
    /// Lets callers distinguish "finished with text" from "capped mid-tool-call".
    /// </summary>
    public const string IterationCapMarker = "[agent loop hit MaxToolIterations cap without a final text turn]";

    /// <summary>
    /// Fallback when tools ran but the model returned blank final text (gemma4).
    /// Prefer a short continue line over an empty chat bubble / Host throw.
    /// </summary>
    public const string EmptyAfterToolsMarker =
        "That step finished. Continuing from where I left off.";

    /// <summary>
    /// Fallback when the model returned blank with no tools — never surface "".
    /// </summary>
    public const string EmptyNoToolsMarker =
        "I didn't catch a clear reply just then. Say that again or tell me the next step.";

    private readonly HttpClient _http;
    private readonly InferenceOptions _options;
    private readonly ILogger<OllamaInferenceClient> _logger;
    private readonly IToolRegistry? _toolRegistry;
    private readonly IUeLiveSignal _ueLive;
    private readonly IVisionDescribeClient _vision;
    private readonly IVisionClickCoordMap? _visionClickMap;

    /// <summary>
    /// DI-friendly constructor (the one <c>AddHttpClient&lt;OllamaInferenceClient&gt;</c>
    /// should bind). Annotated with <see cref="ActivatorUtilitiesConstructorAttribute"/>
    /// to disambiguate from the 4-arg overload below — without this, once
    /// <c>IToolRegistry</c> is registered in the container, <c>ActivatorUtilities</c>
    /// sees both constructors as applicable and throws
    /// <c>InvalidOperationException: Multiple constructors accepting all given
    /// argument types</c> on the first chat request.
    /// </summary>
    [ActivatorUtilitiesConstructor]
    public OllamaInferenceClient(
        HttpClient http,
        IOptions<InferenceOptions> options,
        ILogger<OllamaInferenceClient> logger,
        IUeLiveSignal ueLive,
        IVisionDescribeClient vision,
        IVisionClickCoordMap visionClickMap)
        : this(http, options, logger, toolRegistry: null, ueLive, vision, visionClickMap)
    {
    }

    /// <param name="toolRegistry">
    /// Optional tool registry for <see cref="CompleteWithToolsAsync"/>. May be
    /// <c>null</c> when the host only uses the single-shot path. The loop
    /// method accepts its own registry argument (callers may pass a scoped
    /// registry per turn); the ctor-injected one is a fallback when the call
    /// does not supply one.
    /// </param>
    public OllamaInferenceClient(
        HttpClient http,
        IOptions<InferenceOptions> options,
        ILogger<OllamaInferenceClient> logger,
        IToolRegistry? toolRegistry,
        IUeLiveSignal? ueLive = null,
        IVisionDescribeClient? vision = null,
        IVisionClickCoordMap? visionClickMap = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _toolRegistry = toolRegistry;
        _ueLive = ueLive ?? new NullUeLiveSignal();
        _vision = vision ?? new NullVisionDescribeClient();
        _visionClickMap = visionClickMap;
    }

    public async Task<string> CompleteAsync(
        string prompt,
        string? systemPreamble = null,
        CancellationToken cancellationToken = default,
        int? maxTokens = null)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Prompt must be non-empty.", nameof(prompt));

        var numPredict = maxTokens is > 0 ? maxTokens.Value : _options.MaxTokens;

        var options = new OllamaGenerateOptions { NumPredict = numPredict };
        if (_options.NumCtx > 0)
            options.NumCtx = _options.NumCtx;

        var chatModel = InferenceModelRouting.ResolveChatModel(_options);
        var payload = new OllamaGenerateRequest
        {
            Model = chatModel,
            Prompt = prompt,
            System = string.IsNullOrWhiteSpace(systemPreamble) ? null : systemPreamble.Trim(),
            Stream = false,
            // Thinking models otherwise spend num_predict on CoT and leave response empty.
            Think = _options.ThinkEnabled,
            Options = options
        };

        if (_options.PreferOpenAiCompat)
        {
            var openAiMessages = new List<OpenAiChatMessage>();
            if (!string.IsNullOrWhiteSpace(systemPreamble))
            {
                openAiMessages.Add(new OpenAiChatMessage
                {
                    Role = "system",
                    Content = systemPreamble.Trim()
                });
            }

            openAiMessages.Add(new OpenAiChatMessage
            {
                Role = "user",
                Content = prompt
            });

            var openAiPayload = new OpenAiChatRequest
            {
                Model = chatModel,
                Messages = openAiMessages,
                MaxTokens = numPredict,
                Stream = false
            };

            using var openAiResponse = await PostJsonFixedLengthAsync(
                "v1/chat/completions",
                openAiPayload,
                cancellationToken).ConfigureAwait(false);

            var openAiBody = await openAiResponse.Content.ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!openAiResponse.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "OpenAI-compat generate failed: {Status} {Body}",
                    (int)openAiResponse.StatusCode,
                    TextUtil.Truncate(openAiBody, 400));
                openAiResponse.EnsureSuccessStatusCode();
            }

            return TryParseOpenAiAssistantMessage(openAiBody)?.Content ?? string.Empty;
        }

        using var response = await _http.PostAsJsonAsync(
            "api/generate",
            payload,
            JsonOptions,
            cancellationToken).ConfigureAwait(false);

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning(
                "Ollama generate failed: {Status} {Body}",
                (int)response.StatusCode,
                TextUtil.Truncate(body, 400));
            response.EnsureSuccessStatusCode();
        }

        var parsed = JsonSerializer.Deserialize<OllamaGenerateResponse>(body, JsonOptions);
        return parsed?.Response ?? string.Empty;
    }

    /// <summary>
    /// Agent loop over <c>POST /api/chat</c>. Sends <paramref name="messages"/>
    /// + <paramref name="tools"/>, parses <c>tool_calls</c>, dispatches via
    /// <paramref name="registry"/> (falls back to the ctor-injected
    /// <see cref="IToolRegistry"/> when <paramref name="registry"/> is null),
    /// appends <c>{role:"tool",name,content}</c> results, re-prompts, and
    /// returns the final assistant text. Capped at
    /// <see cref="InferenceOptions.MaxToolIterations"/>.
    /// <para>
    /// ISSUE-20260726-001 fallback: when <c>tool_calls</c> is null/empty and
    /// tools are advertised, the loop attempts to parse
    /// <c>message.content</c> as a JSON object matching
    /// <c>{ "name":"...", "arguments":{...} }</c> and dispatches it as a tool
    /// call when <c>name</c> matches a registered tool. This recovers the
    /// known qwen2.5 leak (bare JSON in content with <c>tool_calls: null</c>).
    /// </para>
    /// </summary>
    public async Task<string> CompleteWithToolsAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools,
        IToolRegistry? registry = null,
        CancellationToken cancellationToken = default,
        ToolLoopOptions? loopOptions = null)
    {
        if (messages is null)
            throw new ArgumentNullException(nameof(messages));
        if (messages.Count == 0)
            throw new ArgumentException("messages must contain at least one turn.", nameof(messages));

        var toolRegistry = registry ?? _toolRegistry
            ?? throw new ArgumentNullException(
                nameof(registry),
                "CompleteWithToolsAsync requires an IToolRegistry (pass one, or inject one via the 4-arg ctor).");

        var cap = Math.Max(1, _options.MaxToolIterations);
        var ollamaMessages = BuildInitialMessages(messages);
        var ollamaTools = BuildTools(tools);
        var toolNames = BuildToolNameSet(tools);
        var forceToolName = loopOptions?.ForceToolName?.Trim();
        if (!string.IsNullOrEmpty(forceToolName) && !toolNames.Contains(forceToolName))
        {
            _logger.LogDebug(
                "Ollama tool_choice force ignored — tool '{Name}' not in advertised tools.",
                forceToolName);
            forceToolName = null;
        }

        // Track the last assistant text so the cap-return path has something
        // to surface when the model's final turn emitted only tool_calls.
        var lastAssistantText = string.Empty;
        // True after any tool dispatch this loop — empty final text must not
        // wipe the turn (gemma4 often returns blank after desktop_* tools).
        var toolsDispatched = false;
        var emptyFinalNudgeUsed = false;

        // BED-168: ForceTool stays active until a tool_calls round is processed
        // (dispatch or refuse). Text-only on a force round must not end the
        // loop — soft-dispatch workflow_execute when a session id is known,
        // otherwise one forced retry nudge, then give up.
        // BED-180: desktop_open_app pure-open turns Process.Start immediately
        // (no LLM wait) and return a short confirm.
        var forceConsumed = false;
        var forceNudgeUsed = false;

        var ueLive = _ueLive.IsUeLive;
        var toolModel = !string.IsNullOrWhiteSpace(loopOptions?.ModelOverride)
            ? loopOptions!.ModelOverride!.Trim()
            : InferenceModelRouting.ResolveToolModel(_options, ueLive);
        var toolNumCtx = InferenceModelRouting.ResolveToolNumCtx(_options, ueLive);

        _logger.LogInformation(
            "Ollama agent loop start: model={Model} ueLive={UeLive} messages={Count} tools={ToolCount} forceTool={Force} maxIter={Cap} numCtx={NumCtx}",
            toolModel,
            ueLive,
            ollamaMessages.Count,
            ollamaTools.Count,
            forceToolName ?? "(none)",
            cap,
            toolNumCtx);

        // PROP-13: browser_navigate without an http(s) URL → ask, no model, no about:blank.
        if (string.Equals(forceToolName, "browser_navigate", StringComparison.Ordinal)
            && !DesktopToolIntent.TryExtractNavigateUrl(GetLastUserContent(ollamaMessages), out _))
        {
            _logger.LogInformation(
                "Ollama ForceTool browser_navigate aborted — no http(s) URL in user message.");
            return DesktopToolIntent.MissingNavigateUrlReply;
        }

        if (!string.IsNullOrEmpty(forceToolName)
            && (TrySoftDispatchForcedOpenApp(forceToolName, ollamaMessages, out var preOpenCalls)
                || TrySoftDispatchForcedTool(forceToolName, ollamaMessages, out preOpenCalls))
            && preOpenCalls is { Count: > 0 }
            && (string.Equals(forceToolName, "desktop_open_app", StringComparison.Ordinal)
                || string.Equals(forceToolName, "browser_navigate", StringComparison.Ordinal)))
        {
            var lastUser = GetLastUserContent(ollamaMessages);
            // PROP-13: capture/frame-only follow-on is satisfied by navigate publish —
            // do not defer pre-dispatch.
            var pureOpen = DesktopToolIntent.IsPureOpenPrompt(lastUser, "playwright")
                || (string.Equals(forceToolName, "browser_navigate", StringComparison.Ordinal)
                    && DesktopToolIntent.IsCaptureOnlyBrowserAsk(lastUser));
            // Complex "open URL and click/type…" prompts: do NOT pre-consume ForceTool.
            // Keep exclusive force + companions (browser_health/snapshot) so the
            // model can health-check then navigate without a refused tool stall.
            if (string.Equals(forceToolName, "browser_navigate", StringComparison.Ordinal)
                && !pureOpen)
            {
                _logger.LogInformation(
                    "Ollama ForceTool browser_navigate deferred pre-dispatch (follow-on actions in prompt).");
            }
            else
            {
            DesktopToolIntent.TryResolveOpenAppLaunch(lastUser, out var openApp, out var openArgs);
            DesktopToolIntent.TryExtractNavigateUrl(lastUser, out var navigateUrl);

            ollamaMessages.Add(new OllamaChatMessage
            {
                Role = "assistant",
                Content = string.Empty,
                ToolCalls = preOpenCalls
            });

            var openOk = true;
            foreach (var tc in preOpenCalls)
            {
                var name = tc.Function?.Name ?? string.Empty;
                var args = ParseArguments(tc.Function?.Arguments);
                _logger.LogInformation(
                    "Ollama ForceTool pre-dispatch: tool={Tool} (open/navigate — no LLM wait).",
                    name);
                var result = await toolRegistry.ExecuteAsync(name, args, cancellationToken)
                    .ConfigureAwait(false);
                openOk = openOk && result.Success;
                toolsDispatched = true;
                await AppendToolFeedbackAsync(ollamaMessages, name, result, cancellationToken)
                    .ConfigureAwait(false);
            }

            forceConsumed = true;

            if (pureOpen)
            {
                var toolContent = ollamaMessages.LastOrDefault(m => m.Role == "tool")?.Content;
                if (openOk)
                {
                    var reply = string.Equals(forceToolName, "browser_navigate", StringComparison.Ordinal)
                        ? DesktopToolIntent.BuildOpenedBrowserReply(navigateUrl)
                        : DesktopToolIntent.BuildOpenedReply(
                            string.IsNullOrEmpty(openApp) ? "chrome" : openApp,
                            openArgs,
                            toolContent);
                    _logger.LogInformation(
                        "Ollama ForceTool {Tool} early-exit (pure open): {Reply}",
                        forceToolName,
                        reply);
                    return FirewallAssistantReply(reply);
                }

                // Launch failed — surface the tool error without more LLM rounds.
                return FirewallAssistantReply(string.IsNullOrWhiteSpace(toolContent)
                    ? (string.Equals(forceToolName, "browser_navigate", StringComparison.Ordinal)
                        ? "I couldn't open Victoria's browser."
                        : "I couldn't open that app.")
                    : toolContent!);
            }

            // Non-pure open (e.g. "open Chrome and click…") — continue loop with
            // full tools so the model can finish the rest.
            _logger.LogInformation(
                "Ollama ForceTool {Tool} pre-dispatched; continuing tool-loop for follow-on actions.",
                forceToolName);
            }
        }

        var loopSw = Stopwatch.StartNew();
        for (var iteration = 0; iteration < cap; iteration++)
        {
            var chatOptions = new OllamaChatOptions { NumPredict = _options.MaxTokens };
            if (toolNumCtx > 0)
                chatOptions.NumCtx = toolNumCtx;

            // BED-165/168: while ForceToolName is pending, advertise ONLY that
            // tool (exclusive tools[]) so the model cannot pick a sibling
            // escape hatch (QA-142 AC6 wrong-tool despite forceTool log).
            var forceActive = !forceConsumed && !string.IsNullOrEmpty(forceToolName);
            var wireTools = forceActive
                ? FilterToolsByName(ollamaTools, forceToolName!)
                : ollamaTools;
            var wireToolNames = forceActive
                ? BuildForceToolNameSet(forceToolName!)
                : toolNames;

            var wireToolChoice = BuildWireToolChoice(forceActive ? forceToolName : null, wireTools.Count);
            OllamaChatResponseMessage? msg;
            string body;
            var modelSw = Stopwatch.StartNew();
            // PreferOpenAiCompat (Colibri etc.): always /v1. Else BED-162: /v1 only when
            // forcing tool_choice — native /api/chat ignores object-form tool_choice.
            var useOpenAiCompat = _options.PreferOpenAiCompat || wireToolChoice.HasValue;
            var endpoint = useOpenAiCompat ? "v1/chat/completions" : "api/chat";

            if (useOpenAiCompat)
            {
                // BED-166: OpenAI /v1 requires function.arguments as a JSON
                // *string*. Session history (and in-loop echoes) often carry
                // object-form args from Ollama /api/chat — posting those as
                // objects yields 400:
                //   cannot unmarshal object into Go struct field
                //   .messages.tool_calls.function.arguments of type string
                var openAiPayload = new OpenAiChatRequest
                {
                    Model = toolModel,
                    Messages = ToOpenAiWireMessages(ollamaMessages),
                    Tools = wireTools.Count == 0 ? null : wireTools,
                    ToolChoice = wireToolChoice,
                    MaxTokens = _options.MaxTokens,
                    Stream = false
                };

                using var openAiResponse = await PostJsonFixedLengthAsync(
                    "v1/chat/completions",
                    openAiPayload,
                    cancellationToken).ConfigureAwait(false);

                body = await openAiResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (!openAiResponse.IsSuccessStatusCode)
                {
                    _logger.LogWarning(
                        "[timing] ollama.chat FAILED iter={Iter} ms={Ms} endpoint={Endpoint} status={Status} body={Body}",
                        iteration,
                        modelSw.ElapsedMilliseconds,
                        endpoint,
                        (int)openAiResponse.StatusCode,
                        TextUtil.Truncate(body, 400));
                    openAiResponse.EnsureSuccessStatusCode();
                }

                msg = TryParseOpenAiAssistantMessage(body);
                if (msg is null)
                {
                    _logger.LogWarning(
                        "[timing] ollama.chat empty iter={Iter} ms={Ms} endpoint={Endpoint} body={Body}",
                        iteration, modelSw.ElapsedMilliseconds, endpoint, TextUtil.Truncate(body, 400));
                    return ResolveEmptyLoopExit(lastAssistantText, toolsDispatched, ollamaMessages);
                }

                if (wireToolChoice.HasValue)
                {
                    _logger.LogDebug(
                        "Ollama tool_choice forced via /v1/chat/completions at iteration {Iter} tool={Tool} exclusiveTools={Count}",
                        iteration, forceToolName, wireTools.Count);
                }
            }
            else
            {
                var payload = new OllamaChatRequest
                {
                    Model = toolModel,
                    Messages = ollamaMessages,
                    Tools = wireTools.Count == 0 ? null : wireTools,
                    Stream = false,
                    Think = _options.ThinkEnabled,
                    Options = chatOptions
                };

                using var response = await _http.PostAsJsonAsync(
                    "api/chat",
                    payload,
                    JsonOptions,
                    cancellationToken).ConfigureAwait(false);

                body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning(
                        "[timing] ollama.chat FAILED iter={Iter} ms={Ms} endpoint={Endpoint} status={Status} body={Body}",
                        iteration,
                        modelSw.ElapsedMilliseconds,
                        endpoint,
                        (int)response.StatusCode,
                        TextUtil.Truncate(body, 400));
                    response.EnsureSuccessStatusCode();
                }

                var parsed = JsonSerializer.Deserialize<OllamaChatResponse>(body, JsonOptions);
                msg = parsed?.Message;
                if (msg is null)
                {
                    _logger.LogWarning(
                        "[timing] ollama.chat empty iter={Iter} ms={Ms} endpoint={Endpoint} body={Body}",
                        iteration, modelSw.ElapsedMilliseconds, endpoint, TextUtil.Truncate(body, 400));
                    return ResolveEmptyLoopExit(lastAssistantText, toolsDispatched, ollamaMessages);
                }
            }

            _logger.LogInformation(
                "[timing] ollama.chat iter={Iter} ms={Ms} endpoint={Endpoint} model={Model} toolsOffered={Tools} forceActive={Force}",
                iteration,
                modelSw.ElapsedMilliseconds,
                endpoint,
                toolModel,
                wireTools.Count,
                forceActive);

            var assistantText = msg.Content ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(assistantText))
                lastAssistantText = assistantText;

            // 1. Structured tool_calls (Ollama / OpenAI-compat path).
            var toolCalls = msg.ToolCalls;
            var recovered = false;

            // 2. ISSUE-20260726-001 fallback: qwen2.5 leak — tool call embedded
            //    as bare JSON in message.content with tool_calls: null. Try to
            //    recover so Victoria still acts on the flaky runs.
            //    BED-165: when force is active, only recover the forced tool name.
            if ((toolCalls is null || toolCalls.Count == 0) && wireToolNames.Count > 0)
            {
                var recoveredCalls = TryRecoverToolCallsFromContent(assistantText, wireToolNames);
                if (recoveredCalls is { Count: > 0 })
                {
                    toolCalls = recoveredCalls;
                    recovered = true;
                    _logger.LogInformation(
                        "Ollama tool call recovered from content-embedded JSON at iteration {Iter} (count={Count})",
                        iteration, recoveredCalls.Count);
                    // The leaked-JSON content is the tool call, not assistant
                    // text — drop it from the surfaced "last assistant text"
                    // so the cap path does not return raw JSON to the user.
                    if (!string.IsNullOrWhiteSpace(msg.Content)
                        && ContainsRecoverableToolCall(msg.Content, wireToolNames))
                    {
                        lastAssistantText = string.Empty;
                    }
                }
            }

            if (toolCalls is null || toolCalls.Count == 0)
            {
                if (forceActive
                    && (TrySoftDispatchForcedWorkflowExecute(
                            forceToolName!,
                            ollamaMessages,
                            out var softCalls)
                        || TrySoftDispatchForcedOpenApp(
                            forceToolName!,
                            ollamaMessages,
                            out softCalls)
                        || TrySoftDispatchForcedTool(
                            forceToolName!,
                            ollamaMessages,
                            out softCalls))
                    && softCalls is { Count: > 0 })
                {
                    toolCalls = softCalls;
                    recovered = true;
                    // Soft-dispatch synthesizes the tool call — do not surface
                    // clarification prose as the final assistant text.
                    lastAssistantText = string.Empty;
                    assistantText = string.Empty;
                    _logger.LogInformation(
                        "Ollama ForceTool soft-dispatch: tool={Tool} iter={Iter}.",
                        forceToolName, iteration);
                }
                else if (forceActive && !forceNudgeUsed)
                {
                    forceNudgeUsed = true;
                    ollamaMessages.Add(new OllamaChatMessage
                    {
                        Role = "assistant",
                        Content = assistantText
                    });
                    ollamaMessages.Add(new OllamaChatMessage
                    {
                        Role = "user",
                        Content = BuildForceToolRetryNudge(forceToolName!)
                    });
                    _logger.LogInformation(
                        "Ollama ForceTool text-only on force round — retry nudge for tool={Tool} iter={Iter}.",
                        forceToolName, iteration);
                    continue;
                }
                else
                {
                    // Prefer any earlier non-empty assistant text when the final
                    // post-tool turn is blank (gemma4 habit after desktop_open_app).
                    var textReply = !string.IsNullOrWhiteSpace(assistantText)
                        ? assistantText
                        : lastAssistantText;

                    // Tools ran, model returned blank — one nudge for a status line
                    // before synthesizing. Avoids the Host empty-throw Continue tax.
                    if (string.IsNullOrWhiteSpace(textReply)
                        && toolsDispatched
                        && !emptyFinalNudgeUsed
                        && iteration + 1 < cap)
                    {
                        emptyFinalNudgeUsed = true;
                        ollamaMessages.Add(new OllamaChatMessage
                        {
                            Role = "assistant",
                            Content = assistantText ?? string.Empty
                        });
                        ollamaMessages.Add(new OllamaChatMessage
                        {
                            Role = "user",
                            Content = BuildEmptyFinalNudge()
                        });
                        _logger.LogInformation(
                            "Ollama empty post-tool text — retry nudge for a status line iter={Iter}.",
                            iteration);
                        continue;
                    }

                    _logger.LogDebug(
                        "Ollama agent loop end at iteration {Iter}: text reply (no tool_calls, recovered={Recovered}, forceActive={Force}).",
                        iteration, recovered, forceActive);
                    _logger.LogInformation(
                        "[timing] ollama.loop end iter={Iter} totalMs={Ms} reason=text",
                        iteration,
                        loopSw.ElapsedMilliseconds);

                    if (string.IsNullOrWhiteSpace(textReply) && toolsDispatched)
                    {
                        textReply = SynthesizePostToolContinue(ollamaMessages);
                        _logger.LogInformation(
                            "Ollama empty post-tool text — synthesized continue line iter={Iter}.",
                            iteration);
                    }
                    else if (string.IsNullOrWhiteSpace(textReply))
                    {
                        textReply = EmptyNoToolsMarker;
                        _logger.LogInformation(
                            "Ollama empty text with no tools — synthesized no-tools line iter={Iter}.",
                            iteration);
                    }

                    return FirewallAssistantReply(textReply);
                }
            }

            // Non-null after the text-only gate above (soft-dispatch or model tool_calls).
            var pendingCalls = toolCalls!;

            // Append the assistant turn (with tool_calls) so the conversation
            // shape matches what the model produced. Ollama expects the
            // assistant tool_calls echoed back on the next round.
            ollamaMessages.Add(new OllamaChatMessage
            {
                Role = "assistant",
                Content = assistantText,
                ToolCalls = pendingCalls
            });

            // Dispatch each tool call and append role:"tool" results.
            for (var i = 0; i < pendingCalls.Count; i++)
            {
                var tc = pendingCalls[i];
                var name = tc.Function?.Name ?? string.Empty;
                var args = ParseArguments(tc.Function?.Arguments);

                _logger.LogInformation(
                    "Ollama tool dispatch: iter={Iter} tool#{Index} name={Name} recovered={Recovered}",
                    iteration, i, name, recovered);

                ToolResult result;
                var toolSw = Stopwatch.StartNew();
                // BED-165: hard refuse non-forced names while ForceToolName is
                // active — never execute the escape-hatch tool even if the model
                // invents a call (or content-recovery somehow leaked one).
                if (forceActive
                    && !string.Equals(name, forceToolName, StringComparison.Ordinal))
                {
                    // Some forced screenshot/snapshot flows need an initial
                    // bootstrap step (open/navigate) even if the model
                    // incorrectly tries to call it while ForceToolName is
                    // still pending.
                    if (!IsForceBootstrapTool(forceToolName, name))
                    {
                        _logger.LogWarning(
                            "Ollama forced-tool exclusivity: refused non-forced tool '{Name}' (required={Required}) iter={Iter}",
                            name, forceToolName, iteration);
                        result = new ToolResult(
                            Success: false,
                            Content: $"error: forced tool '{forceToolName}' required; refused '{name}'.",
                            Data: null);
                    }
                    else
                    {
                        result = await toolRegistry.ExecuteAsync(name, args, cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    result = await toolRegistry.ExecuteAsync(name, args, cancellationToken).ConfigureAwait(false);
                }

                _logger.LogInformation(
                    "[timing] tool.exec iter={Iter} tool#{Index} name={Name} ok={Ok} ms={Ms} contentLen={Len}",
                    iteration, i, name, result.Success, toolSw.ElapsedMilliseconds, result.Content?.Length ?? 0);

                toolsDispatched = true;

                // BED-125: tool Content is the string the model reads. Screenshot
                // bytes attach as images[] (never JSON Data). Gemma4 also gets a
                // synthetic user turn with the PNG — Ollama vision attends to
                // user-role images, not tool-role.
                await AppendToolFeedbackAsync(ollamaMessages, name, result, cancellationToken)
                    .ConfigureAwait(false);
            }

            // BED-168: preserve ForceTool for known bootstrap tool calls
            // (open/navigate before snapshot/screenshot) so the forced
            // snapshot step isn't "lost", but consume force for wrong tool
            // calls (so we can return the model's assistant text instead of
            // spinning in the forced loop).
            if (forceActive)
            {
                var hasForcedTool = pendingCalls.Any(tc => string.Equals(
                    tc.Function?.Name ?? string.Empty,
                    forceToolName,
                    StringComparison.Ordinal));

                // If the model tried to run some other non-forced tool that
                // isn't a known bootstrap step, we should treat the ForceTool
                // round as handled (consume force) to avoid repeated nudge
                // loops.
                var hasWrongNonBootstrapTool = pendingCalls.Any(tc =>
                {
                    var name = tc.Function?.Name ?? string.Empty;
                    return !string.Equals(name, forceToolName, StringComparison.Ordinal)
                           && !IsForceBootstrapTool(forceToolName, name);
                });

                // browser_snapshot force is satisfied by desktop_screenshot —
                // AT-SPI may be down; a PNG unsticks the Login/UI loop.
                var hasSatisfyingAlternate = pendingCalls.Any(tc =>
                    IsForceSatisfyingAlternate(forceToolName, tc.Function?.Name ?? string.Empty));

                forceConsumed = hasForcedTool || hasWrongNonBootstrapTool || hasSatisfyingAlternate;
            }
        }

        _logger.LogWarning(
            "[timing] ollama.loop CAP iter={Cap} totalMs={Ms} — returning last assistant text or cap marker.",
            cap,
            loopSw.ElapsedMilliseconds);
        // Cap mid-tool-call must keep IterationCapMarker so WorkContinuation
        // auto-continues. Empty post-tool text is handled on the text-only exit.
        return string.IsNullOrEmpty(lastAssistantText)
            ? IterationCapMarker
            : FirewallAssistantReply(lastAssistantText);
    }

    private string ResolveEmptyLoopExit(
        string lastAssistantText,
        bool toolsDispatched,
        IReadOnlyList<OllamaChatMessage> messages)
    {
        if (!string.IsNullOrWhiteSpace(lastAssistantText))
            return FirewallAssistantReply(lastAssistantText);
        if (toolsDispatched)
            return FirewallAssistantReply(SynthesizePostToolContinue(messages));
        return EmptyNoToolsMarker;
    }

    /// <summary>
    /// POST JSON with an explicit <c>Content-Length</c> body.
    /// Colibri (and some other OpenAI-compat servers) reject chunked
    /// <c>Transfer-Encoding</c> from <see cref="HttpClientJsonExtensions.PostAsJsonAsync{TValue}(HttpClient, string?, TValue, JsonSerializerOptions?, CancellationToken)"/>.
    /// </summary>
    private async Task<HttpResponseMessage> PostJsonFixedLengthAsync<T>(
        string relativeUrl,
        T payload,
        CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json")
        {
            CharSet = "utf-8"
        };
        return await _http.PostAsync(relativeUrl, content, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// User nudge after a blank post-tool assistant turn so gemma4 emits a short
    /// status instead of ending the Host turn empty.
    /// </summary>
    private static string BuildEmptyFinalNudge() =>
        "Reply in one short sentence about what you just did with the tool(s) and what you will do next.";

    /// <summary>
    /// Non-empty continue line when the model still returns blank after tools.
    /// Prefer the last tool Content snippet when it is short and readable.
    /// </summary>
    private static string SynthesizePostToolContinue(IReadOnlyList<OllamaChatMessage> messages)
    {
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            var m = messages[i];
            if (m is null || !string.Equals(m.Role, "tool", StringComparison.OrdinalIgnoreCase))
                continue;
            var content = (m.Content ?? string.Empty).Trim();
            if (content.Length == 0)
                continue;
            // Screenshot / huge payloads are not chat-worthy.
            if (content.Length > 240 || content.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                break;
            if (content.StartsWith("error:", StringComparison.OrdinalIgnoreCase))
                return content.Length > 200 ? content[..200].TrimEnd() + "…" : content;
            return EmptyAfterToolsMarker + " (" + TruncateForContinue(content, 120) + ")";
        }

        return EmptyAfterToolsMarker;
    }

    private static string TruncateForContinue(string text, int max)
    {
        var flat = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (flat.Length <= max)
            return flat;
        return flat[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>
    /// PROP-13.2: never surface unrecovered tool markup as the chat bubble.
    /// Does not log tag arguments.
    /// </summary>
    private string FirewallAssistantReply(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply))
            return reply ?? string.Empty;
        if (!ToolCallTextRecovery.LooksLikeUnrecoveredToolMarkup(reply))
            return reply;
        _logger.LogWarning("Ollama reply firewall: stripped unrecovered tool markup from assistant reply.");
        return "I couldn't complete that tool action. Please try again.";
    }

    private static List<OllamaChatMessage> BuildInitialMessages(IReadOnlyList<ChatMessage> messages)
    {
        var list = new List<OllamaChatMessage>(messages.Count);
        foreach (var m in messages)
        {
            if (m is null) continue;
            list.Add(new OllamaChatMessage
            {
                Role = string.IsNullOrWhiteSpace(m.Role) ? "user" : m.Role,
                Content = m.Content,
                Name = m.Name
                // ToolCalls on initial messages are rare (only set on assistant
                // turns the loop itself produces); we forward them to keep the
                // shape faithful if a caller pre-seeds an assistant tool-call turn.
                ,
                ToolCalls = ConvertToolCalls(m.ToolCalls),
                Images = m.Images is { Count: > 0 } ? m.Images.ToList() : null
            });
        }
        return list;
    }

    private static List<OllamaToolCallDto>? ConvertToolCalls(IReadOnlyList<ChatToolCall>? calls)
    {
        if (calls is null || calls.Count == 0) return null;
        var list = new List<OllamaToolCallDto>(calls.Count);
        foreach (var c in calls)
        {
            if (c?.Function is null) continue;
            list.Add(new OllamaToolCallDto
            {
                Function = new OllamaFunctionCallDto
                {
                    Name = c.Function.Name,
                    // Keep object-form in the in-memory conversation (native
                    // /api/chat accepts objects). /v1 posts go through
                    // ToOpenAiWireMessages which stringifies arguments.
                    Arguments = c.Function.Arguments
                }
            });
        }
        return list;
    }

    /// <summary>
    /// Attach a tool result to the in-loop conversation. Screenshot bytes go on a
    /// follow-up <c>user</c> message only (BED-125) — Ollama/Gemma attend to
    /// user-role images. Prior loop images are stripped so multi-step computer
    /// use does not accumulate multi‑MB vision context. When a vision sidecar
    /// (Synthetic) is configured, a text description is prepended so weak local
    /// vision models still get readable UI content.
    /// </summary>
    private async Task AppendToolFeedbackAsync(
        List<OllamaChatMessage> ollamaMessages,
        string name,
        ToolResult result,
        CancellationToken cancellationToken)
    {
        var prepared = ToolImagePayload.TryPrepareFromToolData(result.Data);
        List<string>? images = null;
        if (prepared is { } frame)
            images = new List<string> { Convert.ToBase64String(frame.Jpeg) };

        // Text-only tool role — do not double-attach the PNG here.
        ollamaMessages.Add(new OllamaChatMessage
        {
            Role = "tool",
            Name = name,
            Content = result.Content ?? string.Empty,
            Images = null
        });

        if (images is { Count: > 0 })
        {
            StripPriorVisionImages(ollamaMessages);
            _logger.LogInformation(
                "Ollama vision attach: tool={Tool} images={Count} b64Chars={Chars}",
                name,
                images.Count,
                images[0].Length);

            string? sidecar = null;
            if (_vision.IsConfigured)
            {
                sidecar = await _vision.DescribeScreenshotAsync(name, images, cancellationToken)
                    .ConfigureAwait(false);
            }

            var scaleHint = prepared is { } scaled
                ? ToolImagePayload.FormatClickScaleHint(
                    scaled.SourceWidth,
                    scaled.SourceHeight,
                    scaled.VisionWidth,
                    scaled.VisionHeight)
                : null;
            if (prepared is { } noted)
            {
                _visionClickMap?.NoteFrame(
                    noted.SourceWidth,
                    noted.SourceHeight,
                    noted.VisionWidth,
                    noted.VisionHeight);
            }
            // Empty sidecar content is not a blank screen: keep the JPEG attached
            // and do not invent a sidecar description.
            var sidecarEmpty = _vision.IsConfigured && string.IsNullOrWhiteSpace(sidecar);
            var followUp = BuildVisionUserFollowUp(
                name, result.Content, sidecar, scaleHint, sidecarEmpty);
            ollamaMessages.Add(new OllamaChatMessage
            {
                Role = "user",
                Content = followUp,
                // Still attach pixels for local multimodal models; sidecar text is primary
                // when local vision fails (repeating placeholders / blank reads).
                Images = images
            });
            return;
        }

        if (ToolImagePayload.IsVisionCaptureTool(name))
        {
            _logger.LogWarning(
                "Ollama vision: tool={Tool} returned no attachable image (missing bytes or over size cap after compress)",
                name);
        }
    }

    /// <summary>Drop Images from earlier messages so only the latest frame is sent.</summary>
    private static void StripPriorVisionImages(List<OllamaChatMessage> messages)
    {
        for (var i = 0; i < messages.Count; i++)
        {
            var m = messages[i];
            if (m?.Images is not { Count: > 0 })
                continue;
            messages[i] = new OllamaChatMessage
            {
                Role = m.Role,
                Content = m.Content,
                Name = m.Name,
                ToolCalls = m.ToolCalls,
                Images = null
            };
        }
    }

    private static string BuildVisionUserFollowUp(
        string tool,
        string? content,
        string? sidecarDescription = null,
        string? clickScaleHint = null,
        bool sidecarEmpty = false)
    {
        var hint =
            "[Vision] A JPEG from " + tool + " of the Ubuntu VM framebuffer is attached. " +
            "Coordinates are guest pixels (origin 0,0) — not Windows monitors and not the VirtualBox window. " +
            (string.IsNullOrWhiteSpace(clickScaleHint) ? "" : clickScaleHint.Trim() + " ") +
            "Look at the image before clicking. For labeled controls (Login, Sign in, links, inputs) " +
            "prefer browser_snapshot / browser_click_text / browser_fill. " +
            "desktop_click x,y uses the guest framebuffer grid from the scale note above — never a window center for in-page UI. " +
            ComputerUseGuidance.ViewportRule;
        if (!string.IsNullOrWhiteSpace(sidecarDescription))
        {
            hint +=
                "\n\n[Vision sidecar — authoritative UI read; trust this over a blank/corrupted local view]\n"
                + sidecarDescription.Trim();
        }
        else if (sidecarEmpty)
        {
            hint +=
                "\n\n[Vision] Sidecar returned no description. The screenshot succeeded and the JPEG is attached. " +
                "Use the attached pixels. Do not treat a missing sidecar description as a blank or unreadable screen.";
        }

        if (string.IsNullOrWhiteSpace(content))
            return hint;
        return hint + "\n" + content.Trim();
    }

    /// <summary>
    /// BED-166: clone conversation messages for OpenAI-compat <c>/v1</c> so
    /// every <c>tool_calls[].function.arguments</c> is a JSON <b>string</b> on
    /// the wire (not an object). Preserves <c>images[]</c> and, when present,
    /// also emits OpenAI <c>image_url</c> content parts so vision survives
    /// ForceTool rounds. Leaves in-memory loop messages unchanged.
    /// </summary>
    private static List<OpenAiChatMessage> ToOpenAiWireMessages(IReadOnlyList<OllamaChatMessage> messages)
    {
        var list = new List<OpenAiChatMessage>(messages.Count);
        foreach (var m in messages)
        {
            if (m is null) continue;
            list.Add(new OpenAiChatMessage
            {
                Role = m.Role,
                Content = ToOpenAiContent(m),
                Name = m.Name,
                ToolCalls = ToOpenAiWireToolCalls(m.ToolCalls),
                Images = m.Images is { Count: > 0 } ? m.Images : null
            });
        }
        return list;
    }

    private static object? ToOpenAiContent(OllamaChatMessage m)
    {
        if (m.Images is not { Count: > 0 })
            return m.Content;

        var parts = new List<object>(1 + m.Images.Count)
        {
            new { type = "text", text = m.Content ?? string.Empty }
        };
        foreach (var img in m.Images)
        {
            if (string.IsNullOrWhiteSpace(img))
                continue;
            parts.Add(new
            {
                type = "image_url",
                imageUrl = new
                {
                    url = (ToolImagePayload.LooksLikeJpegBase64(img) ? "data:image/jpeg;base64," : "data:image/png;base64,")
                          + img
                }
            });
        }

        return parts;
    }

    private static List<OllamaToolCallDto>? ToOpenAiWireToolCalls(IReadOnlyList<OllamaToolCallDto>? calls)
    {
        if (calls is null || calls.Count == 0) return null;
        var list = new List<OllamaToolCallDto>(calls.Count);
        foreach (var c in calls)
        {
            if (c?.Function is null) continue;
            list.Add(new OllamaToolCallDto
            {
                Function = new OllamaFunctionCallDto
                {
                    Name = c.Function.Name,
                    Arguments = StringifyArgumentsForOpenAi(c.Function.Arguments)
                }
            });
        }
        return list;
    }

    /// <summary>
    /// Re-serialize parsed arguments (object form) to a JSON <b>string</b>
    /// JsonElement so System.Text.Json emits a quoted string on the wire —
    /// matching OpenAI / Ollama <c>/v1/chat/completions</c>. Null/missing →
    /// <c>"{}"</c>. Already-string values pass through.
    /// </summary>
    private static JsonElement StringifyArgumentsForOpenAi(JsonElement? args)
    {
        string asString;
        if (!args.HasValue || args.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            asString = "{}";
        }
        else
        {
            asString = args.Value.ValueKind switch
            {
                JsonValueKind.String => args.Value.GetString() ?? "{}",
                JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Number
                    or JsonValueKind.True or JsonValueKind.False
                    => args.Value.GetRawText(),
                _ => "{}"
            };
        }

        return JsonSerializer.SerializeToElement(asString);
    }

    private static List<OllamaToolDto> BuildTools(IReadOnlyList<ToolDefinition> tools)
    {
        if (tools is null || tools.Count == 0) return new List<OllamaToolDto>(0);
        var list = new List<OllamaToolDto>(tools.Count);
        foreach (var t in tools)
        {
            if (t is null) continue;
            list.Add(new OllamaToolDto
            {
                Type = "function",
                Function = new OllamaFunctionDto
                {
                    Name = t.Name,
                    Description = t.Description,
                    Parameters = t.Parameters
                }
            });
        }
        return list;
    }

    /// <summary>
    /// BED-165: exclusive <c>tools[]</c> for a forced iteration — only the
    /// named function is advertised so the model cannot escape to siblings.
    /// </summary>
    private static List<OllamaToolDto> FilterToolsByName(
        IReadOnlyList<OllamaToolDto> tools,
        string forceToolName)
    {
        if (tools is null || tools.Count == 0) return new List<OllamaToolDto>(0);
        var allowed = BuildForceToolNameSet(forceToolName);
        var list = new List<OllamaToolDto>(allowed.Count);
        foreach (var t in tools)
        {
            if (t?.Function is null) continue;
            if (allowed.Contains(t.Function.Name))
                list.Add(t);
        }
        return list;
    }

    private static HashSet<string> BuildToolNameSet(IReadOnlyList<ToolDefinition> tools)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (tools is null) return set;
        foreach (var t in tools)
        {
            if (t is null) continue;
            if (!string.IsNullOrWhiteSpace(t.Name))
                set.Add(t.Name);
        }
        return set;
    }

    /// <summary>
    /// BED-162/168: object-form <c>tool_choice</c> while ForceTool is active;
    /// otherwise omit (Ollama auto). Never send tool_choice when no tools are
    /// advertised.
    /// </summary>
    private static JsonElement? BuildWireToolChoice(string? forceToolName, int toolCount)
    {
        if (toolCount == 0)
            return null;
        if (string.IsNullOrWhiteSpace(forceToolName))
            return null;

        var json = $"{{\"type\":\"function\",\"function\":{{\"name\":{JsonSerializer.Serialize(forceToolName)}}}}}";
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    /// <summary>
    /// BED-168: when ForceTool requires <c>workflow_execute</c> and the model
    /// returned clarification prose, synthesize a tool call if a workflow id
    /// is already present in session history / prior tool_call args.
    /// </summary>
    private static bool TrySoftDispatchForcedWorkflowExecute(
        string forceToolName,
        IReadOnlyList<OllamaChatMessage> messages,
        out List<OllamaToolCallDto>? softCalls)
    {
        softCalls = null;
        if (!string.Equals(forceToolName, "workflow_execute", StringComparison.Ordinal))
            return false;

        var texts = new List<string?>(messages.Count);
        var argObjects = new List<JsonElement?>();
        foreach (var m in messages)
        {
            if (m is null) continue;
            texts.Add(m.Content);
            if (m.ToolCalls is null) continue;
            foreach (var tc in m.ToolCalls)
            {
                if (tc?.Function?.Arguments is { } args)
                    argObjects.Add(args);
            }
        }

        if (!WorkflowToolIntent.TryFindLatestWorkflowId(texts, argObjects, out var id))
            return false;

        var argsJson = $"{{\"id\":{id},\"all\":true}}";
        softCalls = new List<OllamaToolCallDto>(1)
        {
            new OllamaToolCallDto
            {
                Function = new OllamaFunctionCallDto
                {
                    Name = "workflow_execute",
                    Arguments = JsonDocument.Parse(argsJson).RootElement.Clone()
                }
            }
        };
        return true;
    }

    /// <summary>
    /// BED-180: when ForceTool requires <c>desktop_open_app</c>, synthesize
    /// args from the latest user open/launch phrase (no LLM required).
    /// </summary>
    private static bool TrySoftDispatchForcedOpenApp(
        string forceToolName,
        IReadOnlyList<OllamaChatMessage> messages,
        out List<OllamaToolCallDto>? softCalls)
    {
        softCalls = null;
        if (!string.Equals(forceToolName, "desktop_open_app", StringComparison.Ordinal))
            return false;

        var lastUser = GetLastUserContent(messages);
        if (!DesktopToolIntent.TryResolveOpenAppLaunch(lastUser, out var app, out var launchArgs))
            return false;

        var argsJson = launchArgs is null
            ? $"{{\"app\":{JsonSerializer.Serialize(app)}}}"
            : $"{{\"app\":{JsonSerializer.Serialize(app)},\"args\":{JsonSerializer.Serialize(launchArgs)}}}";
        softCalls = new List<OllamaToolCallDto>(1)
        {
            new OllamaToolCallDto
            {
                Function = new OllamaFunctionCallDto
                {
                    Name = "desktop_open_app",
                    Arguments = JsonDocument.Parse(argsJson).RootElement.Clone()
                }
            }
        };
        return true;
    }

    /// <summary>
    /// When ForceTool is set and gemma4 emits prose/tags instead of tool_calls,
    /// synthesize the forced call from NL context (no LLM wait).
    /// </summary>
    private static bool TrySoftDispatchForcedTool(
        string forceToolName,
        IReadOnlyList<OllamaChatMessage> messages,
        out List<OllamaToolCallDto>? softCalls)
    {
        softCalls = null;
        var lastUser = GetLastUserContent(messages);
        string argsJson;

        switch (forceToolName)
        {
            case "list_desktop_windows":
            case "desktop_screenshot":
            case "browser_back":
            case "browser_tabs":
                argsJson = "{}";
                break;
            case "browser_navigate":
                // PROP-13: never invent about:blank — caller must supply http(s).
                if (!DesktopToolIntent.TryExtractNavigateUrl(lastUser, out var url))
                    return false;
                argsJson = "{\"url\":" + JsonSerializer.Serialize(url) + "}";
                break;
            case "browser_snapshot":
            {
                var query = DesktopToolIntent.TryExtractBrowserSnapshotQuery(lastUser);
                argsJson = query is null
                    ? "{}"
                    : $"{{\"query\":{JsonSerializer.Serialize(query)}}}";
                break;
            }
            default:
                return false;
        }

        softCalls = new List<OllamaToolCallDto>(1)
        {
            new()
            {
                Function = new OllamaFunctionCallDto
                {
                    Name = forceToolName,
                    Arguments = JsonDocument.Parse(argsJson).RootElement.Clone()
                }
            }
        };
        return true;
    }

    private static string? GetLastUserContent(IReadOnlyList<OllamaChatMessage> messages)
    {
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            var m = messages[i];
            if (m is null) continue;
            if (!string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase))
                continue;
            return m.Content;
        }

        return null;
    }

    /// <summary>
    /// BED-168: user nudge appended after a ForceTool text-only clarification
    /// so the next forced round still requires a real tool call.
    /// </summary>
    private static string BuildForceToolRetryNudge(string forceToolName)
    {
        if (string.Equals(forceToolName, "workflow_execute", StringComparison.Ordinal))
        {
            return
                "You must call workflow_execute now with the workflow id from prior tool results in this session " +
                "and all=true. Do not ask for clarification or reply with prose — emit the tool call only.";
        }

        if (string.Equals(forceToolName, "workflow_create", StringComparison.Ordinal))
        {
            return
                "You must call workflow_create now with a name and steps. " +
                "Do not describe the plan in prose — emit the tool call only.";
        }

        if (string.Equals(forceToolName, "desktop_open_app", StringComparison.Ordinal))
        {
            return
                "You must call desktop_open_app now with a non-browser alias " +
                "(notepad, explorer, cmd, powershell). " +
                "Do not list windows or screenshot — emit the tool call only.";
        }

        if (string.Equals(forceToolName, "desktop_screenshot", StringComparison.Ordinal))
        {
            return
                "You must call desktop_screenshot now. Do not reply with prose — emit the tool call only. " +
                "After the PNG arrives, use browser_snapshot / browser_click_text or desktop_click with coords from the image.";
        }

        if (string.Equals(forceToolName, "browser_snapshot", StringComparison.Ordinal))
        {
            return
                "You must call browser_snapshot now (optional query for Login/Sign in), " +
                "OR desktop_screenshot if AT-SPI/snapshot is unavailable. " +
                "Do not reply with prose — emit the tool call only.";
        }

        if (string.Equals(forceToolName, "browser_navigate", StringComparison.Ordinal))
        {
            return
                "You must call browser_navigate now with a full http(s) url. " +
                "Do not reply with prose — emit the tool call only.";
        }

        return
            $"You must call the {forceToolName} tool now. " +
            "Do not ask for clarification or reply with prose — emit the tool call only.";
    }

    /// <summary>
    /// Allowlist of "bootstrap" / escape-hatch tools that are safe to run while a
    /// ForceToolName is pending (e.g. opening/navigating before snapshotting,
    /// or desktop_screenshot when AT-SPI browser_snapshot is down) without
    /// treating the call as a hard refuse.
    /// </summary>
    private static bool IsForceBootstrapTool(string? forceToolName, string toolName) =>
        !string.IsNullOrWhiteSpace(forceToolName)
        && ((string.Equals(forceToolName, "browser_navigate", StringComparison.Ordinal)
             && (string.Equals(toolName, "browser_health", StringComparison.Ordinal)
                 || string.Equals(toolName, "browser_snapshot", StringComparison.Ordinal)
                 || string.Equals(toolName, "browser_tabs", StringComparison.Ordinal)))
            || (string.Equals(forceToolName, "browser_snapshot", StringComparison.Ordinal)
             && (string.Equals(toolName, "browser_navigate", StringComparison.Ordinal)
                 || string.Equals(toolName, "browser_health", StringComparison.Ordinal)
                 || string.Equals(toolName, "desktop_screenshot", StringComparison.Ordinal)))
            || (string.Equals(forceToolName, "browser_click_text", StringComparison.Ordinal)
                && (string.Equals(toolName, "browser_navigate", StringComparison.Ordinal)
                    || string.Equals(toolName, "browser_snapshot", StringComparison.Ordinal)
                    || string.Equals(toolName, "browser_fill", StringComparison.Ordinal)
                    // Guest AT-SPI / click_text may be down — allow pixel path bootstrap.
                    || string.Equals(toolName, "desktop_screenshot", StringComparison.Ordinal)
                    || string.Equals(toolName, "desktop_click", StringComparison.Ordinal)))
            || (string.Equals(forceToolName, "desktop_screenshot", StringComparison.Ordinal)
                && (string.Equals(toolName, "browser_navigate", StringComparison.Ordinal)
                    || string.Equals(toolName, "desktop_open_app", StringComparison.Ordinal))));

    /// <summary>
    /// Alternates that fulfill the forced intent (consume ForceTool).
    /// </summary>
    private static bool IsForceSatisfyingAlternate(string? forceToolName, string toolName) =>
        (string.Equals(forceToolName, "browser_snapshot", StringComparison.Ordinal)
         && string.Equals(toolName, "desktop_screenshot", StringComparison.Ordinal))
        || (string.Equals(forceToolName, "browser_click_text", StringComparison.Ordinal)
            && (string.Equals(toolName, "browser_fill", StringComparison.Ordinal)
                || string.Equals(toolName, "browser_click", StringComparison.Ordinal)
                // Pixel click on the guest fulfills Login when AT-SPI click_text cannot.
                || string.Equals(toolName, "desktop_click", StringComparison.Ordinal)
                || string.Equals(toolName, "desktop_screenshot", StringComparison.Ordinal)));

    private static HashSet<string> BuildForceToolNameSet(string forceToolName)
    {
        var set = new HashSet<string>(StringComparer.Ordinal) { forceToolName };
        foreach (var companion in ForceToolCompanions(forceToolName))
            set.Add(companion);
        return set;
    }

    private static IEnumerable<string> ForceToolCompanions(string forceToolName)
    {
        if (string.Equals(forceToolName, "browser_navigate", StringComparison.Ordinal))
        {
            // Health/snapshot before navigate is normal model hygiene; do not
            // exclusivity-refuse them (PM-01 2026-09-16 CUA/Playwright unblock).
            yield return "browser_health";
            yield return "browser_snapshot";
            yield return "browser_tabs";
        }
        else if (string.Equals(forceToolName, "browser_snapshot", StringComparison.Ordinal))
        {
            yield return "desktop_screenshot";
            yield return "browser_navigate";
            yield return "browser_health";
        }
        else if (string.Equals(forceToolName, "browser_click_text", StringComparison.Ordinal))
        {
            yield return "browser_navigate";
            yield return "browser_snapshot";
            yield return "browser_fill";
            yield return "desktop_screenshot";
            yield return "desktop_click";
        }
        else if (string.Equals(forceToolName, "desktop_screenshot", StringComparison.Ordinal))
        {
            // Open/navigate bootstrap only — keep click out of the forced tools[]
            // so exclusivity still requires the PNG first.
            yield return "browser_navigate";
            yield return "desktop_open_app";
        }
    }

    /// <summary>
    /// Parse OpenAI-compatible <c>/v1/chat/completions</c> into the same
    /// assistant message DTO used by the native Ollama loop (BED-162).
    /// </summary>
    private OllamaChatResponseMessage? TryParseOpenAiAssistantMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
            {
                return null;
            }

            var choice0 = choices[0];
            if (!choice0.TryGetProperty("message", out var message)
                || message.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var content = message.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()
                : null;

            List<OllamaToolCallDto>? toolCalls = null;
            if (message.TryGetProperty("tool_calls", out var tcs)
                && tcs.ValueKind == JsonValueKind.Array
                && tcs.GetArrayLength() > 0)
            {
                toolCalls = new List<OllamaToolCallDto>(tcs.GetArrayLength());
                foreach (var tc in tcs.EnumerateArray())
                {
                    if (!tc.TryGetProperty("function", out var fn) || fn.ValueKind != JsonValueKind.Object)
                        continue;
                    var name = fn.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                        ? n.GetString() ?? ""
                        : "";
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    JsonElement? argsEl = null;
                    if (fn.TryGetProperty("arguments", out var rawArgs))
                    {
                        argsEl = rawArgs.ValueKind switch
                        {
                            JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Number
                                or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null
                                => rawArgs.Clone(),
                            JsonValueKind.String => ParseStringArguments(rawArgs.GetString()),
                            _ => null
                        };
                    }

                    toolCalls.Add(new OllamaToolCallDto
                    {
                        Function = new OllamaFunctionCallDto
                        {
                            Name = name,
                            Arguments = argsEl
                        }
                    });
                }

                if (toolCalls.Count == 0)
                    toolCalls = null;
            }

            return new OllamaChatResponseMessage
            {
                Content = content,
                ToolCalls = toolCalls
            };
        }
        catch (JsonException ex)
        {
            _logger.LogDebug(ex, "Failed to parse OpenAI-compat chat completion body");
            return null;
        }
    }

    /// <summary>
    /// ISSUE-20260726-001: when the model leaks a tool call as bare JSON in
    /// <c>message.content</c> (qwen2.5 family flakiness — ollama #13968,
    /// #12174), attempt to recover it. Accept either:
    /// <list>
    /// <item>Gemma4 <c>&lt;execute_tool&gt; name{args} &lt;/execute_tool&gt;</c> tags.</item>
    /// <item>Gemma4 <c>&lt;|tool_call&gt;call:name{args}&lt;tool_call|&gt;</c> tokens.</item>
    /// <item>A pure JSON object <c>{"name":"...","arguments":{...}}</c> (whole content).</item>
    /// <item>A JSON object embedded in text (extracted via brace matching).</item>
    /// </list>
    /// Returns recovered tool calls only when <c>name</c> matches a
    /// registered tool. Returns null when the content is not a recoverable
    /// tool call (treated as a normal text reply). Mirrors the Hermes
    /// <c>TryRecoverToolCallsFromContent</c> in <c>HermesHttpClient</c> (BED-127).
    /// </summary>
    private List<OllamaToolCallDto>? TryRecoverToolCallsFromContent(string content, HashSet<string> toolNames)
    {
        if (string.IsNullOrWhiteSpace(content) || toolNames.Count == 0)
            return null;

        if (!ToolCallTextRecovery.TryRecover(content, toolNames, out var recovered)
            || recovered.Count == 0)
        {
            return null;
        }

        var calls = new List<OllamaToolCallDto>(recovered.Count);
        foreach (var item in recovered)
        {
            calls.Add(new OllamaToolCallDto
            {
                Function = new OllamaFunctionCallDto
                {
                    Name = item.Name,
                    Arguments = item.Arguments
                }
            });
        }

        return calls;
    }

    private bool ContainsRecoverableToolCall(string? content, HashSet<string> toolNames)
        => ToolCallTextRecovery.LooksLikeToolLeak(content, toolNames)
           || TryRecoverToolCallsFromContent(content ?? "", toolNames) is { Count: > 0 };

    private static JsonElement? ParseStringArguments(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Ollama has shipped <c>arguments</c> as both a JSON object and a JSON
    /// string across versions. Parse defensively: if it's a string, parse it
    /// back to a JsonElement; if it's already an object, pass it through; if
    /// missing/null, return <c>default(JsonElement)</c> (the registry handles
    /// that as "no args").
    /// </summary>
    private static JsonElement ParseArguments(JsonElement? raw)
    {
        if (!raw.HasValue)
            return default;

        var el = raw.Value;
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
            case JsonValueKind.Array:
            case JsonValueKind.Number:
            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.Null:
                return el;
            case JsonValueKind.String:
                var s = el.GetString();
                if (string.IsNullOrWhiteSpace(s))
                    return default;
                try
                {
                    using var doc = JsonDocument.Parse(s);
                    return doc.RootElement.Clone();
                }
                catch (JsonException)
                {
                    // Not parseable JSON — surface as a string-valued element so
                    // the tool sees the raw value rather than losing it.
                    return el;
                }
            default:
                return el;
        }
    }

    private sealed class OllamaGenerateRequest
    {
        public string Model { get; set; } = string.Empty;
        public string Prompt { get; set; } = string.Empty;
        public string? System { get; set; }
        public bool Stream { get; set; }
        public bool Think { get; set; }
        public OllamaGenerateOptions? Options { get; set; }
    }

    private sealed class OllamaGenerateOptions
    {
        public int NumPredict { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? NumCtx { get; set; }
    }

    private sealed class OllamaGenerateResponse
    {
        public string? Response { get; set; }
    }

    private sealed class OllamaChatRequest
    {
        public string Model { get; set; } = string.Empty;
        public List<OllamaChatMessage> Messages { get; set; } = new();
        public List<OllamaToolDto>? Tools { get; set; }

        /// <summary>
        /// BED-162: OpenAI-compatible <c>tool_choice</c>. Object form forces a
        /// function; omitted when null (auto). Native /api/chat may ignore this —
        /// forced turns use <see cref="OpenAiChatRequest"/> on /v1 instead.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public JsonElement? ToolChoice { get; set; }

        public bool Stream { get; set; }
        public bool Think { get; set; }
        public OllamaChatOptions? Options { get; set; }
    }

    /// <summary>OpenAI-compat request used when forcing <c>tool_choice</c> (BED-162).</summary>
    private sealed class OpenAiChatRequest
    {
        public string Model { get; set; } = string.Empty;
        public List<OpenAiChatMessage> Messages { get; set; } = new();
        public List<OllamaToolDto>? Tools { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public JsonElement? ToolChoice { get; set; }

        public int MaxTokens { get; set; }
        public bool Stream { get; set; }
    }

    private sealed class OllamaChatOptions
    {
        public int NumPredict { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? NumCtx { get; set; }
    }

    private sealed class OllamaChatMessage
    {
        public string Role { get; set; } = "user";
        public string? Content { get; set; }
        public string? Name { get; set; }
        public List<OllamaToolCallDto>? ToolCalls { get; set; }

        /// <summary>Base64 image payloads (no data-URI prefix) for vision models.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? Images { get; set; }
    }

    /// <summary>
    /// /v1 clone of <see cref="OllamaChatMessage"/> whose <c>Content</c> may be
    /// a string or OpenAI multimodal parts (text + image_url).
    /// </summary>
    private sealed class OpenAiChatMessage
    {
        public string Role { get; set; } = "user";

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public object? Content { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Name { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<OllamaToolCallDto>? ToolCalls { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? Images { get; set; }
    }

    private sealed class OllamaToolCallDto
    {
        public OllamaFunctionCallDto Function { get; set; } = new();
    }

    private sealed class OllamaFunctionCallDto
    {
        public string Name { get; set; } = string.Empty;
        public JsonElement? Arguments { get; set; }
    }

    private sealed class OllamaToolDto
    {
        public string Type { get; set; } = "function";
        public OllamaFunctionDto Function { get; set; } = new();
    }

    private sealed class OllamaFunctionDto
    {
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public JsonElement Parameters { get; set; }
    }

    private sealed class OllamaChatResponse
    {
        public OllamaChatResponseMessage? Message { get; set; }
    }

    private sealed class OllamaChatResponseMessage
    {
        public string? Content { get; set; }
        public List<OllamaToolCallDto>? ToolCalls { get; set; }
    }
}
