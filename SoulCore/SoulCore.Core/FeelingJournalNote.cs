namespace SoulCore.Core;

/// <summary>
/// Feeling-book body: the feeling word, then the plain cause.
/// Scaffold (valence numbers, want[…] strings, prior reflections) is not a cause.
/// </summary>
public static class FeelingJournalNote
{
    public static bool TryCompose(
        string label,
        IReadOnlyList<string> recent,
        out string body,
        out string cause)
    {
        body = "";
        cause = "";
        var word = (label ?? "").Trim();
        if (!IsFeelingWord(word))
            return false;

        var found = FindCause(recent);
        if (found is null)
            return false;

        cause = found;
        body = word + "\n\n" + found;
        return true;
    }

    public static string? FindCause(IReadOnlyList<string>? recent)
    {
        if (recent is null)
            return null;

        foreach (var row in recent)
        {
            var cause = CauseFrom(row);
            if (cause is not null)
                return cause;
        }

        return null;
    }

    public static bool IsScaffold(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return true;

        return text.Contains("want[", StringComparison.OrdinalIgnoreCase)
               || text.Contains("[Reflection]", StringComparison.OrdinalIgnoreCase)
               || text.Contains("In this moment I feel", StringComparison.OrdinalIgnoreCase)
               || text.Contains("I am feeling", StringComparison.OrdinalIgnoreCase)
               || text.Contains("(v=", StringComparison.OrdinalIgnoreCase)
               || text.Contains("emotion=", StringComparison.OrdinalIgnoreCase)
               || text.Contains("soul-loop", StringComparison.OrdinalIgnoreCase);
    }

    private static string? CauseFrom(string? row)
    {
        if (string.IsNullOrWhiteSpace(row) || IsScaffold(row))
            return null;

        var text = row.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        const string said = "Kayleigh said:";
        var idx = text.IndexOf(said, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            var rest = text[(idx + said.Length)..];
            var replyAt = rest.IndexOf("\nI replied:", StringComparison.OrdinalIgnoreCase);
            if (replyAt >= 0)
                rest = rest[..replyAt];
            rest = Collapse(rest);
            if (rest.Length == 0 || IsScaffold(rest))
                return null;
            return TrimLen("Kayleigh said: " + rest);
        }

        var line = Collapse(text);
        var nl = line.IndexOf('\n');
        if (nl >= 0)
            line = line[..nl];
        if (line.Length < 12 || IsScaffold(line))
            return null;
        return TrimLen(line);
    }

    private static bool IsFeelingWord(string word)
    {
        if (word.Length is 0 or > 24)
            return false;
        foreach (var c in word)
        {
            if (!char.IsLetter(c) && c != '-')
                return false;
        }

        return true;
    }

    private static string Collapse(string text)
    {
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', parts).Trim();
    }

    private static string TrimLen(string text)
    {
        var t = text.Trim();
        if (t.Length > 280)
            t = t[..277].TrimEnd() + "…";
        if (t.Length > 0 && t[^1] is not ('.' or '?' or '!' or '…'))
            t += ".";
        return t;
    }
}
