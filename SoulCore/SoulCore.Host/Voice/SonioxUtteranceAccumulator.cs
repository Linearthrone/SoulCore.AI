using System.Text;

namespace SoulCore.Host.Voice;

/// <summary>
/// Collects Soniox realtime final tokens into one utterance per turn.
/// <para>
/// Soniox streams finals continuously, several per second. Emitting a chat turn on
/// every final splits one spoken sentence across several turns, so the finals are held
/// here until the turn actually ends: Soniox's endpoint marker with
/// <c>enable_endpoint_detection</c>, the stream closing, the operator releasing
/// push-to-talk, or <see cref="SilenceTimeout"/> elapsing with nothing new arriving.
/// </para>
/// </summary>
public sealed class SonioxUtteranceAccumulator
{
    /// <summary>Soniox endpoint-detection marker: the speaker finished an utterance.</summary>
    public const string EndpointMarker = "<end>";

    /// <summary>Soniox stream-finished marker: no more tokens will arrive.</summary>
    public const string StreamFinishedMarker = "<fin>";

    /// <summary>Quiet span after the newest final that closes the utterance on its own.</summary>
    public static readonly TimeSpan DefaultSilenceTimeout = TimeSpan.FromMilliseconds(1200);

    private readonly StringBuilder _finals = new();
    private readonly object _gate = new();
    private DateTimeOffset? _lastFinalAt;
    private DateTimeOffset? _lastActivityAt;

    public SonioxUtteranceAccumulator(TimeSpan? silenceTimeout = null)
    {
        var timeout = silenceTimeout ?? DefaultSilenceTimeout;
        SilenceTimeout = timeout > TimeSpan.Zero ? timeout : DefaultSilenceTimeout;
    }

    public TimeSpan SilenceTimeout { get; }

    /// <summary>One token off the Soniox wire.</summary>
    public readonly record struct Token(string? Text, bool IsFinal);

    /// <summary>
    /// What the caller should do with one websocket message.
    /// <paramref name="Partial"/> is the live preview (finals so far plus the non-final tail).
    /// <paramref name="Utterance"/> is non-null only when the turn closed.
    /// </summary>
    public readonly record struct Update(string? Partial, string? Utterance);

    /// <summary>True while finals are held back waiting for the turn to end.</summary>
    public bool HasPendingText
    {
        get
        {
            lock (_gate)
                return _finals.ToString().Trim().Length > 0;
        }
    }

    /// <summary>Newest final arrival, for the silence timeout. Null when nothing is pending.</summary>
    public DateTimeOffset? LastFinalAt
    {
        get
        {
            lock (_gate)
                return _lastFinalAt;
        }
    }

    /// <summary>
    /// Folds one websocket message in. Returns a preview, and the finished utterance when
    /// Soniox reported an endpoint or the stream finished.
    /// </summary>
    public Update Ingest(IReadOnlyList<Token> tokens, DateTimeOffset now)
    {
        if (tokens is null || tokens.Count == 0)
            return new Update(null, null);

        var nonFinal = new StringBuilder();
        var turnEnded = false;

        lock (_gate)
        {
            foreach (var token in tokens)
            {
                var text = token.Text ?? string.Empty;
                if (IsTurnMarker(text))
                {
                    turnEnded = true;
                    continue;
                }

                if (token.IsFinal)
                {
                    if (text.Length == 0)
                        continue;
                    _finals.Append(text);
                    _lastFinalAt = now;
                    _lastActivityAt = now;
                }
                else
                {
                    nonFinal.Append(text);
                    if (text.Length > 0)
                        _lastActivityAt = now;
                }
            }

            var utterance = turnEnded ? TakeUnlocked() : null;
            if (utterance is not null)
                return new Update(null, utterance);

            var preview = (_finals.ToString() + nonFinal).Trim();
            return new Update(preview.Length == 0 ? null : preview, null);
        }
    }

    /// <summary>
    /// Closes the utterance now — push-to-talk released, call ended, or the socket closed.
    /// Null when nothing is pending.
    /// </summary>
    public string? Flush()
    {
        lock (_gate)
            return TakeUnlocked();
    }

    /// <summary>
    /// Closes the utterance when <see cref="SilenceTimeout"/> has passed since the newest
    /// final. Null while the speaker is still going, or when nothing is pending.
    /// </summary>
    public string? TakeIfSilent(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_lastActivityAt is not { } last || now - last < SilenceTimeout)
                return null;
            return TakeUnlocked();
        }
    }

    /// <summary>An endpoint or stream-finished marker, not speech.</summary>
    public static bool IsTurnMarker(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var trimmed = text.Trim();
        return trimmed.Equals(EndpointMarker, StringComparison.Ordinal)
            || trimmed.Equals(StreamFinishedMarker, StringComparison.Ordinal);
    }

    private string? TakeUnlocked()
    {
        var text = _finals.ToString().Trim();
        _finals.Clear();
        _lastFinalAt = null;
        _lastActivityAt = null;
        return text.Length == 0 ? null : text;
    }
}
