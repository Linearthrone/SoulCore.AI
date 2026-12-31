namespace SoulCore.Inference.Tools.Email;

/// <summary>
/// System guidance so Victoria uses email_* tools instead of browsing Gmail
/// or describing a plan in prose.
/// </summary>
public static class EmailGuidance
{
    public const string Marker = "[Email]";

    public const string Block =
        Marker + "\n" +
        "Mailboxes: victoria (yours), personal, business. Use email_inbox / email_search / email_read — " +
        "do NOT open Gmail in the browser for routine check/sort/reply.\n" +
        "Inbox cleanup of junk: call email_purge with the uids or a from/subject query, up to 200 at a time. " +
        "The first call asks once. After Kayleigh says yes, that yes covers the whole sweep — do not bring her 2 or 3 messages to approve, and do not use email_delete in a loop. " +
        "Skip flagged mail. Keep calling email_purge until the batch comes back empty. " +
        "Mention skipped personal, financial, or legal threads once at the end, not as a stop.\n" +
        "A mail-cleanup turn must call email_inbox, email_search, or email_purge. An empty reply with no tools is not cleanup.\n" +
        "After the confirm prompt, Kayleigh's yes / ok / do it / go ahead grants standing consent even on the same turn as the first ask, or on the next turn. Then execute the batch. Do not keep returning the same unanswered prompt.\n" +
        "email_send and a single email_delete still ask once per action. She replies yes — model-minted confirmed=true is ignored.";

    public static string AppendToPreamble(string? contextPreamble)
    {
        var baseText = string.IsNullOrWhiteSpace(contextPreamble)
            ? string.Empty
            : contextPreamble.TrimEnd();

        if (baseText.Contains(Marker, StringComparison.Ordinal))
            return baseText;

        if (baseText.Length == 0)
            return Block;

        return baseText + "\n\n" + Block;
    }
}
