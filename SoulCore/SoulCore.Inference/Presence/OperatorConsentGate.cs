using System.Text.RegularExpressions;

namespace SoulCore.Inference.Presence;

/// <summary>
/// PROP-17.1: host-side one-shot consent for email/MT4 writes.
/// Model-minted <c>confirmed=true</c> is never consent — only LinearThrone/Kayleigh
/// (chat affirmative or companion-token POST) can <see cref="Grant"/>.
/// </summary>
public interface IOperatorConsentGate
{
    void Grant(string scope);

    /// <summary>
    /// Stays granted until the host process ends. Used for an inbox junk sweep
    /// so Kayleigh is not asked again for every handful.
    /// </summary>
    void GrantStanding(string scope);

    bool IsStanding(string scope);
    bool TryConsume(string scope);
    void NotePending(string scope);
    string? PendingScope { get; }
    bool TryGrantFromUserText(string? userText);

    /// <summary>
    /// Clears a deferred yes from the previous chat turn so an unrelated
    /// earlier affirmative cannot grant a later purge prompt.
    /// </summary>
    void BeginTurn();
}

/// <summary>
/// Companion <c>POST /settings/consent</c>: inbox junk sweep stays granted
/// for the process; other scopes stay one-shot.
/// </summary>
public static class OperatorConsentGrant
{
    public static void ApplyPostedScope(IOperatorConsentGate consent, string scope)
    {
        ArgumentNullException.ThrowIfNull(consent);
        var s = (scope ?? "").Trim();
        if (s.Length == 0)
            return;
        if (string.Equals(s, OperatorConsentGate.EmailPurge, StringComparison.OrdinalIgnoreCase))
            consent.GrantStanding(s);
        else
            consent.Grant(s);
    }
}

public sealed class OperatorConsentGate : IOperatorConsentGate
{
    public const string EmailSend = "email_send";
    public const string EmailDelete = "email_delete";
    public const string EmailPurge = "email_purge";
    public const string Mt4Write = "mt4_write";

    private static readonly Regex Affirmative = new(
        @"^(?:yes|y|ok|okay|confirm|confirmed|do it|go ahead|approved?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// The whole turn is the yes itself. A leading ok on classwork or chat
    /// must not authorize a later purge on that same turn.
    /// </summary>
    private static readonly Regex BareAffirmative = new(
        @"^(?:yes|y|ok|okay|confirm|confirmed|do it|go ahead|approved?)[\s!.,]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly object _gate = new();
    private readonly HashSet<string> _granted = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _standing = new(StringComparer.OrdinalIgnoreCase);
    private string? _pending;
    private bool _deferredAffirmative;
    private bool _purgePendingAtTurnStart;

    public string? PendingScope
    {
        get
        {
            lock (_gate)
                return _pending;
        }
    }

    public void Grant(string scope)
    {
        var s = Normalize(scope);
        if (s.Length == 0)
            return;
        lock (_gate)
        {
            _granted.Add(s);
            if (string.Equals(_pending, s, StringComparison.OrdinalIgnoreCase))
                _pending = null;
        }
    }

    public void GrantStanding(string scope)
    {
        var s = Normalize(scope);
        if (s.Length == 0)
            return;
        lock (_gate)
        {
            _standing.Add(s);
            if (string.Equals(_pending, s, StringComparison.OrdinalIgnoreCase))
                _pending = null;
        }
    }

    public bool IsStanding(string scope)
    {
        var s = Normalize(scope);
        if (s.Length == 0)
            return false;
        lock (_gate)
            return _standing.Contains(s);
    }

    public bool TryConsume(string scope)
    {
        var s = Normalize(scope);
        if (s.Length == 0)
            return false;
        lock (_gate)
            return _granted.Remove(s);
    }

    public void BeginTurn()
    {
        lock (_gate)
        {
            _deferredAffirmative = false;
            _purgePendingAtTurnStart = string.Equals(
                _pending, EmailPurge, StringComparison.OrdinalIgnoreCase);
        }
    }

    public void NotePending(string scope)
    {
        var s = Normalize(scope);
        if (s.Length == 0)
            return;
        var grantPurgeNow = false;
        lock (_gate)
        {
            _pending = s;
            grantPurgeNow = _deferredAffirmative
                && string.Equals(s, EmailPurge, StringComparison.OrdinalIgnoreCase);
        }

        if (grantPurgeNow)
            GrantStanding(s);
    }

    public bool TryGrantFromUserText(string? userText)
    {
        if (string.IsNullOrWhiteSpace(userText) || !Affirmative.IsMatch(userText.Trim()))
            return false;

        var text = userText.Trim();
        string? pending;
        var purgePendingAtStart = false;
        lock (_gate)
        {
            pending = _pending;
            purgePendingAtStart = _purgePendingAtTurnStart;
            if (pending is null)
            {
                // Same-turn yes may arm purge only for a bare yes/do it,
                // or a mail-cleanup ask that also starts with yes/ok/do it.
                if (CanArmSameTurnPurge(text))
                    _deferredAffirmative = true;
                return false;
            }
        }

        if (string.Equals(pending, EmailPurge, StringComparison.OrdinalIgnoreCase))
        {
            // Following-turn yes after the prompt, or a same-turn mail/bare yes.
            // An unrelated leading ok must not GrantStanding just because purge asked later.
            if (!purgePendingAtStart && !CanArmSameTurnPurge(text))
                return false;
            GrantStanding(pending);
        }
        else
        {
            Grant(pending);
        }

        lock (_gate)
            _deferredAffirmative = false;
        return true;
    }

    /// <summary>
    /// Same-turn standing purge: bare yes/do it, or a mail-cleanup / purge ask
    /// that also starts with yes / ok / do it / go ahead. A cleanup ask alone
    /// is not consent.
    /// </summary>
    public static bool CanArmSameTurnPurge(string? userText)
    {
        if (string.IsNullOrWhiteSpace(userText))
            return false;
        var text = userText.Trim();
        if (BareAffirmative.IsMatch(text))
            return true;
        return Affirmative.IsMatch(text) && WorkContinuation.IsMailCleanup(text);
    }

    private static string Normalize(string? scope) => (scope ?? "").Trim().ToLowerInvariant();
}
