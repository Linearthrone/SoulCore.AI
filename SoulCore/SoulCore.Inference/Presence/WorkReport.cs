namespace SoulCore.Inference.Presence;

/// <summary>
/// Long work replies belong in a research paper. Chat keeps a short summary that names it.
/// </summary>
public static class WorkReport
{
    /// <summary>Replies at least this long, after tools, are filed instead of pasted into chat.</summary>
    public const int FileAtChars = 1400;

    public static bool ShouldFile(string? reply, bool wrotePaper, bool usedTools)
    {
        if (!usedTools || wrotePaper || string.IsNullOrWhiteSpace(reply))
            return false;
        if (reply.Length < FileAtChars)
            return false;
        if (WorkContinuation.HitToolCap(reply) || WorkContinuation.HitEmptyAfterTools(reply))
            return false;
        return true;
    }

    public static string TitleFrom(string reply)
    {
        var line = reply.Replace('\r', ' ').Replace('\n', ' ').Trim();
        var stop = line.IndexOf(". ", StringComparison.Ordinal);
        if (stop is > 12 and < 90)
            line = line[..(stop + 1)];
        if (line.Length > 90)
            line = line[..90].TrimEnd() + "…";
        return line.Length == 0 ? "Work notes" : line;
    }

    public static string ChatSummary(string reply, string subjectTitle, string paperTitle, long paperId)
    {
        var body = reply.Replace("\r\n", "\n").Trim();
        var paraEnd = body.IndexOf("\n\n", StringComparison.Ordinal);
        var lead = paraEnd > 0 ? body[..paraEnd].Trim() : body;
        if (lead.Length > 480)
            lead = lead[..480].TrimEnd() + "…";

        return lead
            + "\n\nThe rest is in the report \""
            + paperTitle
            + "\" under "
            + subjectTitle
            + " (paper "
            + paperId
            + ").";
    }
}
