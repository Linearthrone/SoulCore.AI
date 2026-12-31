using System.Globalization;
using SoulCore.Memory;

namespace SoulCore.Host.Loop;

/// <summary>
/// Quiet-window and interval rules for model-authored Presence reaches.
/// Quiet window: 180 seconds with no desk user/assistant turn, and no prior proactive push.
/// </summary>
public static class ProactiveChatGate
{
    public const int DefaultQuietWindowSeconds = 180;

    /// <summary>
    /// Interval 0 no longer means never. Quiet window is the throttle in that case.
    /// A positive interval still requires tick % interval == 0.
    /// </summary>
    public static bool IntervalAllows(int tick, int intervalTicks)
    {
        if (intervalTicks <= 0)
            return true;
        return tick > 0 && tick % intervalTicks == 0;
    }

    public static TimeSpan ResolveQuietWindow(int quietWindowSeconds)
    {
        var seconds = quietWindowSeconds > 0 ? quietWindowSeconds : DefaultQuietWindowSeconds;
        return TimeSpan.FromSeconds(Math.Clamp(seconds, 30, 3600));
    }

    public static bool IsDeskConversationTurn(ChatTranscriptMessage message)
    {
        if (message is null)
            return false;

        var role = message.Role?.Trim() ?? string.Empty;
        if (!role.Equals("user", StringComparison.OrdinalIgnoreCase)
            && !role.Equals("assistant", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var channel = message.Channel?.Trim();
        return string.IsNullOrEmpty(channel)
            || channel.Equals("desk", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsProactiveTurn(ChatTranscriptMessage message)
    {
        var channel = message.Channel?.Trim();
        return !string.IsNullOrEmpty(channel)
            && channel.Equals("proactive", StringComparison.OrdinalIgnoreCase);
    }

    public static bool HasRecentMatchingTurn(
        IReadOnlyList<ChatTranscriptMessage> recent,
        DateTimeOffset utcNow,
        TimeSpan quietWindow,
        Func<ChatTranscriptMessage, bool> match)
    {
        if (recent is null || recent.Count == 0 || quietWindow <= TimeSpan.Zero)
            return false;

        foreach (var message in recent)
        {
            if (!match(message))
                continue;
            if (!TryParseOccurredAt(message.OccurredAt, out var occurred))
                continue;
            if (utcNow - occurred <= quietWindow)
                return true;
        }

        return false;
    }

    public static bool TryParseOccurredAt(string? raw, out DateTimeOffset occurred)
    {
        occurred = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        return DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out occurred);
    }
}
