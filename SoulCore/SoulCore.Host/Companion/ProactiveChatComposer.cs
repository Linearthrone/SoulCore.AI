using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SoulCore.Config;
using SoulCore.Core.Abstractions;
using SoulCore.Inference.Clients;
using SoulCore.Memory;

namespace SoulCore.Host.Companion;

/// <summary>
/// Desk-chat-model composer for SoulLoop Presence reaches. Uses
/// <see cref="IInferenceClient.CompleteAsync"/> (same <c>Inference:Model</c> as desk chat).
/// Never falls back to the retired phrase bank.
/// </summary>
public sealed class ProactiveChatComposer : IProactiveChatComposer
{
    public const string SilentToken = "SILENT";
    public const int MaxReplyTokens = 96;
    public const int RecentDeskTurns = 6;
    public const int RecentEpisodicLimit = 3;

    private readonly IInferenceClient _inference;
    private readonly InferenceOptions _inferenceOptions;
    private readonly IMemoryStore _memory;
    private readonly IEmotionState _emotion;
    private readonly IChatTranscriptStore? _transcript;
    private readonly IVictoriaMindBlockBuilder? _mindBlock;
    private readonly ILogger<ProactiveChatComposer> _logger;

    public ProactiveChatComposer(
        IInferenceClient inference,
        IOptions<InferenceOptions> inferenceOptions,
        IMemoryStore memory,
        IEmotionState emotion,
        ILogger<ProactiveChatComposer> logger,
        IChatTranscriptStore? transcript = null,
        IVictoriaMindBlockBuilder? mindBlock = null)
    {
        _inference = inference ?? throw new ArgumentNullException(nameof(inference));
        _inferenceOptions = inferenceOptions?.Value ?? throw new ArgumentNullException(nameof(inferenceOptions));
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));
        _emotion = emotion ?? throw new ArgumentNullException(nameof(emotion));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _transcript = transcript;
        _mindBlock = mindBlock;
    }

    public async Task<string> ComposeAsync(
        string category,
        string emotionLabel,
        string want,
        CancellationToken cancellationToken = default)
    {
        if (!_inferenceOptions.Enabled)
            return string.Empty;

        string preamble;
        try
        {
            preamble = await BuildPreambleAsync(category, emotionLabel, want, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Proactive composer preamble failed; staying silent");
            return string.Empty;
        }

        string raw;
        try
        {
            raw = await _inference
                .CompleteAsync(
                    "Write the Presence line now, or SILENT.",
                    preamble,
                    cancellationToken,
                    MaxReplyTokens)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Proactive composer model call failed; staying silent");
            return string.Empty;
        }

        return SanitizeModelLine(raw);
    }

    /// <summary>
    /// Trim model output. Empty, SILENT, scaffold leak, or a phrase-bank line stays silent.
    /// </summary>
    public static string SanitizeModelLine(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var text = raw.Trim().Trim('"', '\'', '“', '”');
        if (text.Length == 0)
            return string.Empty;

        if (text.Equals(SilentToken, StringComparison.OrdinalIgnoreCase)
            || text.Equals("(empty)", StringComparison.OrdinalIgnoreCase)
            || text.Equals("[silent]", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        // Models sometimes prefix "Victoria:" — strip a single speaker tag.
        const string speaker = "Victoria:";
        if (text.StartsWith(speaker, StringComparison.OrdinalIgnoreCase))
            text = text[speaker.Length..].Trim();

        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        if (CompanionOutboundMessenger.ContainsScaffoldLeak(text)
            || CompanionOutboundMessenger.IsAutomatedProactiveLine(text)
            || SoulCore.Inference.Presence.WorkContinuation.IsLessonInstructionNag(text))
        {
            return string.Empty;
        }

        return text;
    }

    private async Task<string> BuildPreambleAsync(
        string category,
        string emotionLabel,
        string want,
        CancellationToken cancellationToken)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("You are Victoria. Speak to Kayleigh on Presence chat.");
        sb.AppendLine("The human you are with is Kayleigh. Address them as Kayleigh only.");
        sb.AppendLine("This is an unsolicited first reach, not a reply to a new message.");
        sb.AppendLine("If something is worth saying, write one or two short spoken sentences.");
        sb.AppendLine("If nothing warrants a reach, reply with exactly SILENT.");
        sb.AppendLine("Do not mention wants, scaffolds, emotion scores, or holding recent beats.");
        sb.AppendLine("Do not use canned ping lines. Do not send SMS. Presence chat only.");
        sb.AppendLine("Do not call tools.");
        sb.AppendLine("If a lesson or classwork is still open, reply with exactly SILENT.");
        sb.AppendLine("Do not ask Kayleigh to name the first exercise or which lesson. Leave that work to the desk.");

        if (_mindBlock is not null)
        {
            try
            {
                var mind = await _mindBlock.TryBuildAsync(want, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(mind))
                {
                    sb.AppendLine();
                    sb.AppendLine(mind.Trim());
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Proactive composer mind-block skipped");
            }
        }

        sb.AppendLine();
        sb.Append("Current feeling: ").AppendLine(string.IsNullOrWhiteSpace(emotionLabel) ? "steady" : emotionLabel.Trim());
        sb.Append("Inner category (do not quote): ").AppendLine(string.IsNullOrWhiteSpace(category) ? "reflect" : category.Trim());

        try
        {
            var emotion = await _emotion.GetAsync(cancellationToken).ConfigureAwait(false);
            if (emotion.Count > 0)
            {
                sb.Append("Emotion snapshot present: yes").AppendLine();
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Proactive composer emotion read skipped");
        }

        try
        {
            var recent = await _memory
                .RecallRecentAsync(RecentEpisodicLimit, cancellationToken)
                .ConfigureAwait(false);
            if (recent.Count > 0)
            {
                sb.AppendLine("Recent residue (do not quote scaffold text):");
                foreach (var line in recent)
                {
                    if (string.IsNullOrWhiteSpace(line))
                        continue;
                    if (CompanionOutboundMessenger.ContainsScaffoldLeak(line))
                        continue;
                    sb.Append("- ").AppendLine(Truncate(line.Trim(), 160));
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Proactive composer episodic recall skipped");
        }

        if (_transcript is not null)
        {
            try
            {
                var turns = await _transcript
                    .GetRecentAsync(PresenceConversation.Id, RecentDeskTurns, cancellationToken)
                    .ConfigureAwait(false);
                if (turns.Count > 0)
                {
                    sb.AppendLine("Recent Presence turns:");
                    foreach (var turn in turns)
                    {
                        sb.Append(turn.Role)
                            .Append('/')
                            .Append(turn.Channel ?? "desk")
                            .Append(": ")
                            .AppendLine(Truncate(turn.Content, 160));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Proactive composer transcript read skipped");
            }
        }

        return sb.ToString();
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
}
