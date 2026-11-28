namespace SoulCore.Inference.Presence;

/// <summary>
/// A project book keeps what she did on a piece of work, and what she thought while doing it.
/// It is a copy beside the chat reply. It is not a private journal and not a research subject.
/// </summary>
public static class ProjectBook
{
    public const int MinEntryChars = 40;

    public static bool IsProjectWork(bool usedWorkTools, bool assignmentOpen)
        => usedWorkTools || assignmentOpen;

    /// <summary>
    /// True when this pass is project work with something worth keeping.
    /// Status lines and thin replies are not entries. A long answer with no project work is not an entry.
    /// </summary>
    public static bool ShouldRecord(string? reply, bool projectWork)
    {
        if (!projectWork || string.IsNullOrWhiteSpace(reply))
            return false;
        var text = reply.Trim();
        if (text.Length < MinEntryChars)
            return false;
        if (WorkContinuation.HitToolCap(text) || WorkContinuation.HitEmptyAfterTools(text))
            return false;
        if (string.Equals(text, WorkContinuation.ContinuingLine, StringComparison.Ordinal)
            || string.Equals(text, WorkContinuation.PausedLine, StringComparison.Ordinal))
            return false;
        return true;
    }

    /// <summary>
    /// The chat line is the reply she wrote. A tool round that died on the cap marker stays a short status.
    /// </summary>
    public static string ChatText(string? reply, bool continuing)
        => WorkContinuation.VisibleText(reply ?? "", continuing);

    /// <summary>
    /// Name the book from the assignment, otherwise from what he asked. Never from another subject.
    /// </summary>
    public static string TitleFor(string? assignment, string? userText)
    {
        var source = Useful(assignment) ?? Useful(userText) ?? "Desk work";
        source = source.Replace('\r', ' ').Replace('\n', ' ');
        while (source.Contains("  ", StringComparison.Ordinal))
            source = source.Replace("  ", " ", StringComparison.Ordinal);
        if (source.Length > 80)
            source = source[..80].TrimEnd() + "…";
        return source;
    }

    private static string? Useful(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var t = text.Trim();
        if (string.Equals(t, WorkContinuation.Nudge, StringComparison.Ordinal))
            return null;
        return t;
    }
}
