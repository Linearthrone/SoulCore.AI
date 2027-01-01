using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SoulCore.Adapters.Ws;
using SoulCore.Config;
using SoulCore.Core;
using SoulCore.Core.Abstractions;
using SoulCore.Core.Safety;
using SoulCore.Host.Companion;
using SoulCore.Inference.Presence;
using SoulCore.Memory;
using SoulCore.Protocol;
using System.Globalization;

namespace SoulCore.Host.Loop;

/// <summary>
/// Safe want→act scaffold: proposes a want string only. Never triggers browser/MT4/email/file acts.
/// Unreal verbs are not called from this loop (optional no-op path remains elsewhere if UE down).
/// Private journals are hers to write (journal_write and the post-chat journal pass), not this loop.
/// </summary>
public sealed class SoulLoopScaffold : ISoulLoop
{
    private readonly IEmotionState _emotion;
    private readonly IMemoryStore _memory;
    private readonly ICompanionOutboundMessenger? _outbound;
    private readonly IProactiveChatComposer? _composer;
    private readonly IChatTranscriptStore? _transcript;
    private readonly IInferenceLease? _lease;
    private readonly PresenceWsHub _hub;
    private readonly SoulLoopOptions _options;
    private readonly DriftWatcher _driftWatcher;
    private readonly ILogger<SoulLoopScaffold> _logger;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _tickFlight = new(1, 1);
    private string? _lastWant;
    private int _tickCount;

    public SoulLoopScaffold(
        IEmotionState emotion,
        IMemoryStore memory,
        PresenceWsHub hub,
        IOptions<SoulLoopOptions> options,
        DriftWatcher driftWatcher,
        ILogger<SoulLoopScaffold> logger,
        ICompanionOutboundMessenger? outbound = null,
        IProactiveChatComposer? composer = null,
        IChatTranscriptStore? transcript = null,
        IInferenceLease? lease = null)
    {
        _emotion = emotion ?? throw new ArgumentNullException(nameof(emotion));
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _driftWatcher = driftWatcher ?? throw new ArgumentNullException(nameof(driftWatcher));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _outbound = outbound;
        _composer = composer;
        _transcript = transcript;
        _lease = lease;
    }

    public bool IsEnabled => _options.Enabled;

    public string? LastWant
    {
        get
        {
            lock (_gate)
                return _lastWant;
        }
    }

    public async Task TickAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
        {
            _logger.LogDebug("SoulLoop tick skipped (SoulLoop:Enabled=false)");
            return;
        }

        if (!await _tickFlight.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogDebug("SoulLoop tick skipped (single-flight busy — overlapping caller)");
            return;
        }

        try
        {
            await TickCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _tickFlight.Release();
        }
    }

    private async Task TickCoreAsync(CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, double> emotion;
        try
        {
            emotion = await _emotion.GetAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SoulLoop tick: emotion read failed");
            return;
        }

        var fields = EmotionInfluencePrompt.ReadFields(emotion);
        var label = EmotionInfluencePrompt.DescribeLabel(fields.Valence, fields.Arousal);

        IReadOnlyList<string> recent;
        try
        {
            var limit = Math.Clamp(_options.EpisodicRecallLimit, 0, 20);
            // Include self-reflections here — chat/SMS recall excludes them on purpose.
            if (limit == 0)
            {
                recent = Array.Empty<string>();
            }
            else
            {
                var dated = await _memory
                    .RecallRecentDatedForLoopAsync(limit, cancellationToken)
                    .ConfigureAwait(false);
                recent = dated.Select(d => d.Content).ToList();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SoulLoop tick: episodic recall failed; continuing with emotion-only want");
            recent = Array.Empty<string>();
        }

        var category = SoulLoopWantProposal.Classify(label, fields, recent);
        var want = SoulLoopWantProposal.Propose(label, fields, recent);
        lock (_gate)
            _lastWant = want;

        _logger.LogInformation("SoulLoop want[{Category}]: {Want}", category, want);

        // Safety: record drift each tick (report-only; never blocks the loop).
        // On SLO-exceeded (oldest unacked drift beyond the window), flag the want frame.
        bool driftAlert = false;
        try
        {
            _driftWatcher.RecordDrift(label, fields, want);
            var status = _driftWatcher.GetStatus();
            if (status.SloExceeded)
            {
                driftAlert = true;
                _logger.LogWarning(
                    "SoulLoop drift SLO exceeded: {Unacked} unacked, oldest={OldestMinutes:F1} min ago",
                    status.UnackedReports,
                    status.OldestDriftReport is null
                        ? 0
                        : (DateTimeOffset.UtcNow - status.OldestDriftReport.ObservedAt).TotalMinutes);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "SoulLoop drift record failed (loop continues)");
        }

        // Optional session notify — best-effort; no clients is fine.
        var frame = SoulCoreFrame.Create(
            SoulCoreFrameTypes.LoopWant,
            new
            {
                want,
                category,
                emotionLabel = label,
                valence = fields.Valence,
                arousal = fields.Arousal,
                episodicCount = recent.Count,
                driftAlert
            });

        try
        {
            await _hub.SendAsync(frame.ToJson(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "SoulLoop loop.want broadcast skipped");
        }

        // Episodic self-reflection: write a first-person memory every Nth tick.
        // Throttled to avoid memory bloat (default every 5th tick). Never breaks the loop.
        var tick = Interlocked.Increment(ref _tickCount);
        var interval = _options.ReflectionIntervalTicks;
        if (interval > 0 && tick % interval == 0)
        {
            var reflection = string.Format(
                CultureInfo.InvariantCulture,
                "[Reflection] I am feeling {0} (v={1:F2}, a={2:F2}). {3}",
                label,
                fields.Valence,
                fields.Arousal,
                want);
            try
            {
                await _memory
                    .WriteEpisodicAsync(reflection, "self", cancellationToken)
                    .ConfigureAwait(false);
                _logger.LogInformation(
                    "SoulLoop episodic reflection written: {Reflection}",
                    reflection.Length > 80 ? reflection[..80] + "..." : reflection);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "SoulLoop episodic reflection write failed (loop continues)");
            }
        }

        // Victoria Link: unsolicited chat.done so Kayleigh gets a phone ding without chat.send.
        await MaybePushProactiveChatAsync(tick, category, label, want, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task MaybePushProactiveChatAsync(
        int tick,
        string category,
        string label,
        string want,
        CancellationToken cancellationToken)
    {
        if (_outbound is null || !_options.ProactiveChatEnabled)
            return;

        if (_composer is null)
        {
            _logger.LogDebug("SoulLoop proactive chat skipped (no model composer)");
            return;
        }

        if (!ProactiveChatGate.IntervalAllows(tick, _options.ProactiveChatIntervalTicks))
            return;

        if (_lease is { IsHeld: true })
        {
            _logger.LogDebug(
                "SoulLoop proactive chat skipped (inference lease held by {Holder})",
                _lease.Holder);
            return;
        }

        var quietWindow = ProactiveChatGate.ResolveQuietWindow(_options.ProactiveChatQuietWindowSeconds);
        IReadOnlyList<ChatTranscriptMessage>? presenceTurns;
        try
        {
            presenceTurns = await LoadPresenceTurnsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "SoulLoop proactive Presence transcript read failed; skipping push");
            return;
        }

        if (IsQuietWindowBusy(presenceTurns, quietWindow))
        {
            _logger.LogDebug(
                "SoulLoop proactive chat skipped (quiet window {Seconds}s still active)",
                (int)quietWindow.TotalSeconds);
            return;
        }

        if (IsLessonOpen(presenceTurns))
        {
            _logger.LogDebug("SoulLoop proactive chat skipped (lesson still open)");
            return;
        }

        string text;
        try
        {
            text = await _composer
                .ComposeAsync(category, label, want, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "SoulLoop proactive composer failed (loop continues)");
            return;
        }

        // Only model-authored proactive text belongs in chat. Phrase-bank / scaffold lines
        // are not Victoria speaking — skip them even if ProactiveChatEnabled was forced on.
        if (string.IsNullOrWhiteSpace(text)
            || CompanionOutboundMessenger.ContainsScaffoldLeak(text)
            || CompanionOutboundMessenger.IsAutomatedProactiveLine(text))
        {
            _logger.LogDebug(
                "SoulLoop proactive chat skipped (no model line) category={Category}",
                category);
            return;
        }

        try
        {
            var result = await _outbound
                .PushAsync(text, contactId: null, mediaId: null, streamDelta: false, cancellationToken)
                .ConfigureAwait(false);
            if (result.Ok)
            {
                _logger.LogInformation(
                    "SoulLoop proactive chat pushed frame={FrameId} category={Category}",
                    result.FrameId,
                    category);
            }
            else
            {
                _logger.LogDebug("SoulLoop proactive chat skipped: {Error}", result.Error);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "SoulLoop proactive chat failed (loop continues)");
        }
    }

    /// <summary>Longer Presence lookback so later proactive nags do not hide an open lesson.</summary>
    private const int PresenceLessonLookback = 80;

    private async Task<IReadOnlyList<ChatTranscriptMessage>?> LoadPresenceTurnsAsync(
        CancellationToken cancellationToken)
    {
        if (_transcript is null)
            return null;

        return await _transcript
            .GetRecentAsync(PresenceConversation.Id, PresenceLessonLookback, cancellationToken)
            .ConfigureAwait(false);
    }

    private static bool IsQuietWindowBusy(
        IReadOnlyList<ChatTranscriptMessage>? recent,
        TimeSpan quietWindow)
    {
        if (recent is null)
            return false;

        var now = DateTimeOffset.UtcNow;
        if (ProactiveChatGate.HasRecentMatchingTurn(
                recent, now, quietWindow, ProactiveChatGate.IsDeskConversationTurn))
        {
            return true;
        }

        return ProactiveChatGate.HasRecentMatchingTurn(
            recent, now, quietWindow, ProactiveChatGate.IsProactiveTurn);
    }

    private static bool IsLessonOpen(IReadOnlyList<ChatTranscriptMessage>? recent)
    {
        if (recent is null)
            return false;
        return WorkContinuation.LooksLikeOpenLesson(recent.Select(r => r.Content));
    }

    /// <summary>
    /// Deterministic, low-agency want from emotion + episodic categories. Never requests external tools.
    /// </summary>
    internal static string ProposeWant(
        string label,
        EmotionInfluencePrompt.EmotionFields fields,
        IReadOnlyList<string> recent)
        => SoulLoopWantProposal.Propose(label, fields, recent);
}
