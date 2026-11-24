namespace House.ChatDesktop.Services;

/// <summary>
/// Feeling journal on the desk: the feeling word, then what caused it.
/// Machine lines (valence, want[…], tags, entry ids) stay off this page.
/// </summary>
public static class FeelingJournalDisplay
{
    public static string Reading(string? body)
    {
        var text = (body ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (text.Length == 0)
            return "";

        var parts = text.Split("\n\n", 2, StringSplitOptions.None);
        if (parts.Length == 2 && IsFeelingWord(parts[0]) && !LooksLikeScaffold(parts[1]))
            return parts[0].Trim() + "\n\n" + parts[1].Trim();

        if (LooksLikeScaffold(text))
            return ExtractWord(text) ?? "";

        return text;
    }

    public static bool LooksLikeScaffold(string text) =>
        text.Contains("want[", StringComparison.OrdinalIgnoreCase)
        || text.Contains("(v=", StringComparison.OrdinalIgnoreCase)
        || text.Contains("emotion=", StringComparison.OrdinalIgnoreCase)
        || text.Contains("[Reflection]", StringComparison.OrdinalIgnoreCase)
        || text.Contains("soul-loop", StringComparison.OrdinalIgnoreCase);

    private static bool IsFeelingWord(string value)
    {
        var word = value.Trim();
        if (word.Length is 0 or > 24)
            return false;
        foreach (var c in word)
        {
            if (!char.IsLetter(c) && c != '-')
                return false;
        }

        return true;
    }

    private static string? ExtractWord(string text)
    {
        const string marker = "I feel ";
        var i = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (i < 0)
            return null;
        var rest = text[(i + marker.Length)..].TrimStart();
        var end = 0;
        while (end < rest.Length && (char.IsLetter(rest[end]) || rest[end] == '-'))
            end++;
        return end == 0 ? null : rest[..end].ToLowerInvariant();
    }
}
