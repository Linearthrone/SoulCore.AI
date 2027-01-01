using System.Text;

namespace SoulCore.Core;

/// <summary>
/// Chronology Victoria is handed on every turn, including the first turn after Host restarts.
/// The conversation transcript is the current thread. Similar episodic recall stays separate.
/// </summary>
public static class WakeContinuity
{
    /// <summary>Cap for each quoted line in the preamble block.</summary>
    public const int LineCharLimit = 500;

    /// <summary>One transcript row reduced to what the preamble needs.</summary>
    public readonly record struct ExchangeLine(string Role, string Content, string? OccurredAt);

    /// <summary>
    /// Latest completed exchange. Empty when the tail has no user or assistant text.
    /// </summary>
    public static string BuildLeftOffBlock(
        IReadOnlyList<ExchangeLine> recentOldestFirst,
        DateTimeOffset? utcNow = null,
        TimeZoneInfo? timeZone = null)
    {
        if (recentOldestFirst is null || recentOldestFirst.Count == 0)
            return string.Empty;

        string? user = null;
        string? assistant = null;
        string? at = null;

        for (var i = recentOldestFirst.Count - 1; i >= 0; i--)
        {
            var line = recentOldestFirst[i];
            if (string.IsNullOrWhiteSpace(line.Content))
                continue;

            if (assistant is null && IsAssistant(line.Role))
            {
                assistant = line.Content.Trim();
                at = string.IsNullOrWhiteSpace(line.OccurredAt) ? null : line.OccurredAt.Trim();
                continue;
            }

            if (assistant is not null && IsUser(line.Role))
            {
                user = line.Content.Trim();
                break;
            }
        }

        if (user is null && assistant is null)
            return string.Empty;

        var sb = new StringBuilder();
        sb.Append("[Where we left off]\n");
        sb.Append("This is the current thread. When Kayleigh asks you to continue, resume from this conversation.\n");
        sb.Append(
            "If the left-off work is a routine you already know (Maestro, login), " +
            "use your remembered steps and SOPs — do not start as a beginner. " +
            "Do not invent a different site or course platform.\n");
        if (at is not null)
        {
            var now = utcNow ?? DateTimeOffset.UtcNow;
            var zone = timeZone ?? NowClock.ResolveTimeZone(null);
            var stamp = NowClock.FormatMemoryStamp(at, now, zone);
            sb.Append("Last exchange: ").Append(stamp);
            if (DateTimeOffset.TryParse(
                    at,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal
                        | System.Globalization.DateTimeStyles.AdjustToUniversal,
                    out var when))
            {
                var age = NowClock.FormatRelativeAge(now - when);
                if (!stamp.Contains(age, StringComparison.Ordinal))
                    sb.Append(" — ").Append(age);
            }

            sb.Append('\n');
        }

        if (user is not null)
            sb.Append("Kayleigh: ").Append(Truncate(user)).Append('\n');
        if (assistant is not null)
            sb.Append("Victoria: ").Append(Truncate(assistant)).Append('\n');
        sb.Append('\n');
        return sb.ToString();
    }

    /// <summary>
    /// Last current-course lesson exchange from a durable transcript tail.
    /// Mail and proactive residues after that lesson do not hide it.
    /// </summary>
    public static string BuildLastLessonBlock(
        IReadOnlyList<ExchangeLine> recentOldestFirst,
        Func<string?, bool> isCurrentLessonThread)
    {
        if (recentOldestFirst is null || recentOldestFirst.Count == 0 || isCurrentLessonThread is null)
            return string.Empty;

        string? user = null;
        string? assistant = null;
        string? at = null;
        var hit = -1;

        for (var i = recentOldestFirst.Count - 1; i >= 0; i--)
        {
            var line = recentOldestFirst[i];
            if (string.IsNullOrWhiteSpace(line.Content) || !isCurrentLessonThread(line.Content))
                continue;
            hit = i;
            at = string.IsNullOrWhiteSpace(line.OccurredAt) ? null : line.OccurredAt.Trim();
            if (IsAssistant(line.Role))
                assistant = line.Content.Trim();
            else if (IsUser(line.Role))
                user = line.Content.Trim();
            break;
        }

        if (hit < 0)
            return string.Empty;

        if (assistant is not null && user is null)
        {
            for (var i = hit - 1; i >= 0; i--)
            {
                var line = recentOldestFirst[i];
                if (IsUser(line.Role) && !string.IsNullOrWhiteSpace(line.Content))
                {
                    user = line.Content.Trim();
                    break;
                }
            }
        }
        else if (user is not null && assistant is null)
        {
            for (var i = hit + 1; i < recentOldestFirst.Count; i++)
            {
                var line = recentOldestFirst[i];
                if (IsAssistant(line.Role) && !string.IsNullOrWhiteSpace(line.Content)
                    && isCurrentLessonThread(line.Content))
                {
                    assistant = line.Content.Trim();
                    if (string.IsNullOrWhiteSpace(at) && !string.IsNullOrWhiteSpace(line.OccurredAt))
                        at = line.OccurredAt.Trim();
                    break;
                }
            }
        }

        var sb = new StringBuilder();
        sb.Append("[Last lesson]\n");
        sb.Append(
            "This is the last BE103 / Maestro SQL lesson thread from the durable record. " +
            "Continue from this work. Do not ask Kayleigh which lesson or what is first " +
            "when this thread or the guest frame already shows the exercise. " +
            "BE102 is a finished earlier class, not the current course.\n");
        if (at is not null)
            sb.Append("Last lesson exchange: ").Append(at).Append('\n');
        if (user is not null)
            sb.Append("Kayleigh: ").Append(Truncate(user)).Append('\n');
        if (assistant is not null)
            sb.Append("Victoria: ").Append(Truncate(assistant)).Append('\n');
        sb.Append('\n');
        return sb.ToString();
    }

    private static bool IsUser(string? role) =>
        string.Equals(role, "user", StringComparison.OrdinalIgnoreCase);

    private static bool IsAssistant(string? role) =>
        string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase);

    private static string Truncate(string text) =>
        text.Length <= LineCharLimit ? text : text[..LineCharLimit];
}
