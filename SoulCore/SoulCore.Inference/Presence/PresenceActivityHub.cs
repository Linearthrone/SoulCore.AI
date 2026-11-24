namespace SoulCore.Inference.Presence;

/// <summary>
/// PROP-4: honest "doing now" for Presence HUD — never SoulLoop want slogans.
/// </summary>
public interface IPresenceActivityHub
{
    void NoteChat(string side);

    void NoteTool(string phrase);

    /// <summary>She stopped the current tool. A live chat turn is left alone.</summary>
    void NoteIdle();

    PresenceActivitySnapshot GetSnapshot();
}

public sealed record PresenceActivitySnapshot(
    string Phrase,
    string Source,
    DateTimeOffset? UpdatedAt);

/// <summary>
/// Prefers recent chat, then recent desktop/tool act from <see cref="Tools.Desktop.IDesktopViewHub"/>.
/// When nothing is open the phrase is empty — quiet is not work.
/// </summary>
public sealed class PresenceActivityHub : IPresenceActivityHub
{
    private readonly Tools.Desktop.IDesktopViewHub _desktop;
    private readonly object _gate = new();
    private string? _chatPhrase;
    private DateTimeOffset? _chatAt;
    private string? _toolPhrase;
    private DateTimeOffset? _toolAt;

    public PresenceActivityHub(Tools.Desktop.IDesktopViewHub desktop)
    {
        _desktop = desktop ?? throw new ArgumentNullException(nameof(desktop));
    }

    public void NoteChat(string side)
    {
        var phrase = side.Equals("user", StringComparison.OrdinalIgnoreCase)
            ? "Listening"
            : "In conversation";
        lock (_gate)
        {
            _chatPhrase = phrase;
            _chatAt = DateTimeOffset.UtcNow;
        }
    }

    public void NoteTool(string phrase)
    {
        if (string.IsNullOrWhiteSpace(phrase) || !IsDoing(phrase))
            return;
        lock (_gate)
        {
            _toolPhrase = phrase.Trim();
            _toolAt = DateTimeOffset.UtcNow;
        }
    }

    public void NoteIdle()
    {
        lock (_gate)
        {
            _toolPhrase = null;
            _toolAt = null;
        }
    }

    /// <summary>
    /// True only when the line is something she is actually doing.
    /// Quiet / no-assignment lines stay on the status text and must not pulse the orb.
    /// </summary>
    public static bool IsDoing(string? phrase)
    {
        if (string.IsNullOrWhiteSpace(phrase))
            return false;
        var t = phrase.Trim();
        return !t.Equals("Between talks · quiet", StringComparison.OrdinalIgnoreCase)
               && !t.Equals(WorkContinuation.NoAssignmentPhrase, StringComparison.OrdinalIgnoreCase)
               && !t.Equals("Nothing right now", StringComparison.OrdinalIgnoreCase);
    }

    public PresenceActivitySnapshot GetSnapshot()
    {
        string? chatPhrase;
        DateTimeOffset? chatAt;
        string? toolPhrase;
        DateTimeOffset? toolAt;
        lock (_gate)
        {
            chatPhrase = _chatPhrase;
            chatAt = _chatAt;
            toolPhrase = _toolPhrase;
            toolAt = _toolAt;
        }

        var now = DateTimeOffset.UtcNow;
        var chatFresh = chatAt is { } c
            && now - c < TimeSpan.FromMinutes(3)
            && IsDoing(chatPhrase);
        var toolFresh = toolAt is { } t
            && now - t < TimeSpan.FromMinutes(5)
            && IsDoing(toolPhrase);
        if (chatFresh && toolFresh)
        {
            if (toolAt >= chatAt)
                return new PresenceActivitySnapshot(toolPhrase!, "tool", toolAt);
            return new PresenceActivitySnapshot(chatPhrase!, "chat", chatAt);
        }

        if (chatFresh)
            return new PresenceActivitySnapshot(chatPhrase!, "chat", chatAt);

        if (toolFresh)
            return new PresenceActivitySnapshot(toolPhrase!, "tool", toolAt);

        var desk = _desktop.GetSnapshot();
        if (desk.UpdatedAt is { } u
            && now - u < TimeSpan.FromMinutes(5)
            && IsDoing(desk.LastAction))
        {
            return new PresenceActivitySnapshot(
                HumanizeDesktop(desk.Source, desk.LastAction!),
                desk.Source ?? "desktop",
                u);
        }

        // Nothing open. Empty — Presence shows "Nothing right now" and the orb is not busy.
        return new PresenceActivitySnapshot("", "life", null);
    }

    public static string HumanizeDesktop(string? source, string lastAction)
    {
        var src = (source ?? "desktop").Trim().ToLowerInvariant();
        var act = lastAction.Trim();
        if (act.Length > 80)
            act = act[..77] + "…";

        return src switch
        {
            "eyes" or "eye" => string.IsNullOrWhiteSpace(act) ? "Looking around" : $"Looking — {act}",
            "browser" => string.IsNullOrWhiteSpace(act) ? "Browsing" : $"Browsing — {act}",
            _ => string.IsNullOrWhiteSpace(act) ? "Using the desktop" : act
        };
    }
}
