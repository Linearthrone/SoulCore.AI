namespace SoulCore.Memory;

internal static class MemorySourceNormalizer
{
    /// <summary>SoulLoopScaffold writes reflections with this source label.</summary>
    internal const string SelfReflectionSource = "self";

    /// <summary>Content prefix SoulLoopScaffold puts on every reflection row.</summary>
    internal const string SelfReflectionContentPrefix = "[Reflection]";

    private static readonly HashSet<string> AllowedSources = new(StringComparer.OrdinalIgnoreCase)
    {
        "self", "chat", "imported", "observation", "correction", "system", "model"
    };

    internal static string Normalize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
            return "system";
        var t = s.Trim().ToLowerInvariant();
        return AllowedSources.Contains(t) ? t : "system";
    }

    /// <summary>
    /// SQL predicate fragment (no leading AND) that drops SoulLoop reflection rows from
    /// chat-facing recency. Matches source and the content prefix as a belt-and-suspenders
    /// for older rows.
    /// </summary>
    internal static string ExcludeSelfReflectionSql(string sourceColumn = "source", string contentColumn = "content") =>
        $"({sourceColumn} IS NULL OR {sourceColumn} <> '{SelfReflectionSource}') " +
        $"AND ({contentColumn} IS NULL OR {contentColumn} NOT LIKE '{SelfReflectionContentPrefix}%')";
}
