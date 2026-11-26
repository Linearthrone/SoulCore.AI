using System.Text;

namespace SoulCore.Core;

/// <summary>
/// A few live threads kept in the preamble. Standing work stays when a short
/// thread or a single part of the work is in front of her. Drawn from what
/// Kayleigh said, not from the longest reply.
/// </summary>
public sealed class FocusBoard
{
    public const int StandingCap = 3;
    public const int BriefCap = 2;
    public static readonly TimeSpan BriefHold = TimeSpan.FromHours(6);

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "that", "this", "with", "you", "were", "your", "what", "from", "have", "been",
        "just", "like", "into", "they", "them", "and", "for", "all", "the", "was",
        "not", "does", "then", "when", "will", "about", "there", "here", "making",
        "doing", "project", "main", "want", "need", "please", "going", "other"
    };

    private readonly List<FocusPoint> _points = new();

    public IReadOnlyList<FocusPoint> Points => _points;

    public bool HasPoints
    {
        get
        {
            ExpireBrief(DateTimeOffset.UtcNow);
            return _points.Count > 0;
        }
    }

    public void ReplaceAll(IEnumerable<FocusPoint> points)
    {
        _points.Clear();
        if (points is null)
            return;
        foreach (var point in points)
        {
            if (point is null || string.IsNullOrWhiteSpace(point.What))
                continue;
            _points.Add(point);
        }
    }

    /// <summary>One stored episode: "Kayleigh said:" then "I replied:".</summary>
    public void NoteEpisode(string? episode, DateTimeOffset utc)
    {
        if (string.IsNullOrWhiteSpace(episode))
            return;
        var text = episode.Trim();
        const string userMark = "Kayleigh said:";
        const string replyMark = "\nI replied:";
        var userAt = text.IndexOf(userMark, StringComparison.OrdinalIgnoreCase);
        if (userAt < 0)
            return;
        var userStart = userAt + userMark.Length;
        var replyAt = text.IndexOf(replyMark, userStart, StringComparison.OrdinalIgnoreCase);
        var user = replyAt < 0 ? text[userStart..] : text[userStart..replyAt];
        var reply = replyAt < 0 ? "" : text[(replyAt + replyMark.Length)..];
        var usedAt = reply.IndexOf("\nI used:", StringComparison.OrdinalIgnoreCase);
        if (usedAt >= 0)
            reply = reply[..usedAt];
        Note(user, reply, utc);
    }

    public void Note(string? userText, string? reply, DateTimeOffset utc)
    {
        ExpireBrief(utc);
        var user = (userText ?? string.Empty).Trim();
        if (user.Length == 0)
            return;

        if (IsNoise(user))
        {
            TouchNow(reply, utc);
            return;
        }

        if (IsClosed(user))
        {
            RetireMatching(SentenceWithClose(user));
            if (IsCorrection(user) || IsNewThread(user))
                UpsertStanding(NamedWork(user), utc, replaceWhat: true);
            else
            {
                var next = ClauseAfter(user, "next", "instead");
                if (next.Length > 0 && !IsClosed(next))
                    UpsertStanding(next, utc, replaceWhat: false);
            }

            return;
        }

        if (IsCorrection(user))
        {
            foreach (var point in _points)
                point.Now = "";
            var named = NamedWork(user);
            if (named.Length > 0)
                UpsertStanding(named, utc, replaceWhat: true);
            TouchNow(reply, utc);
            return;
        }

        var existing = BestMatch(user);
        if (existing is not null)
        {
            existing.TouchedAt = utc;
            SetNow(existing, reply);
            return;
        }

        if (IsNewThread(user))
        {
            UpsertStanding(NamedWork(user), utc, replaceWhat: false);
            TouchNow(reply, utc);
            return;
        }

        if (_points.Exists(p => p.Hold == FocusHold.Standing) && !IsBriefAsk(user))
        {
            TouchNow(reply, utc);
            return;
        }

        if (IsBriefAsk(user))
            UpsertBrief(OneLine(user, 180), utc);
    }

    public string Render(DateTimeOffset utc)
    {
        ExpireBrief(utc);
        if (_points.Count == 0)
            return string.Empty;

        var ordered = _points
            .OrderBy(p => p.Hold == FocusHold.Standing ? 0 : 1)
            .ThenBy(p => p.TouchedAt)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine("[Focus]");
        sb.AppendLine("Live threads, drawn from what Kayleigh said and from memory. A part you are figuring out stays a part of its thread. A short thread does not replace a standing one. When a thread is finished it leaves this list.");
        foreach (var point in ordered)
        {
            if (point.Hold == FocusHold.Standing)
                sb.Append("- Standing: ").AppendLine(point.What);
            else
                sb.Append("- Brief, only for a short while: ").AppendLine(point.What);
            if (!string.IsNullOrWhiteSpace(point.Now))
                sb.Append("  In front of you: ").AppendLine(point.Now);
        }

        return sb.ToString().TrimEnd();
    }

    private void UpsertStanding(string what, DateTimeOffset utc, bool replaceWhat)
    {
        what = OneLine(what, 220);
        if (what.Length == 0)
            return;

        var match = BestMatch(what);
        if (match is null && replaceWhat)
            match = Latest(FocusHold.Standing);

        if (match is not null)
        {
            if (replaceWhat || string.IsNullOrWhiteSpace(match.What))
                match.What = what;
            match.Hold = FocusHold.Standing;
            match.TouchedAt = utc;
            return;
        }

        while (_points.Count(p => p.Hold == FocusHold.Standing) >= StandingCap)
        {
            var oldest = _points
                .Where(p => p.Hold == FocusHold.Standing)
                .OrderBy(p => p.TouchedAt)
                .First();
            _points.Remove(oldest);
        }

        _points.Add(new FocusPoint
        {
            Hold = FocusHold.Standing,
            What = what,
            Now = "",
            TouchedAt = utc
        });
    }

    private void UpsertBrief(string what, DateTimeOffset utc)
    {
        if (what.Length == 0)
            return;
        var match = BestMatch(what);
        if (match is not null)
        {
            if (match.Hold == FocusHold.Standing)
                return;
            match.What = what;
            match.TouchedAt = utc;
            return;
        }

        while (_points.Count(p => p.Hold == FocusHold.Brief) >= BriefCap)
        {
            var oldest = _points
                .Where(p => p.Hold == FocusHold.Brief)
                .OrderBy(p => p.TouchedAt)
                .First();
            _points.Remove(oldest);
        }

        _points.Add(new FocusPoint
        {
            Hold = FocusHold.Brief,
            What = what,
            Now = "",
            TouchedAt = utc
        });
    }

    private static string SentenceWithClose(string user)
    {
        var parts = user.Split(new[] { '.', '!', '?' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (IsClosed(part))
                return part;
        }

        return user;
    }

    private void RetireMatching(string user)
    {
        var words = Words(user);
        var doomed = _points.Where(p => Shares(Words(p.What), words)).ToList();
        if (doomed.Count == 0 && Latest(FocusHold.Standing) is { } only && _points.Count(p => p.Hold == FocusHold.Standing) == 1
            && (user.Contains("that project", StringComparison.OrdinalIgnoreCase)
                || user.Contains("this project", StringComparison.OrdinalIgnoreCase)))
            doomed.Add(only);
        foreach (var point in doomed)
            _points.Remove(point);
    }

    private void TouchNow(string? reply, DateTimeOffset utc)
    {
        var standing = Latest(FocusHold.Standing);
        if (standing is null)
            return;
        standing.TouchedAt = utc;
        SetNow(standing, reply);
    }

    private static void SetNow(FocusPoint point, string? reply)
    {
        var line = FirstSentence(reply);
        if (line.Length == 0 || IsNoise(line))
            return;
        point.Now = line;
    }

    private void ExpireBrief(DateTimeOffset utc)
    {
        _points.RemoveAll(p =>
            p.Hold == FocusHold.Brief && utc - p.TouchedAt > BriefHold);
    }

    private FocusPoint? BestMatch(string text)
    {
        var words = Words(text);
        if (words.Count == 0)
            return null;
        FocusPoint? best = null;
        var bestScore = 0;
        foreach (var point in _points)
        {
            var score = Words(point.What).Count(w => words.Contains(w));
            if (score > bestScore)
            {
                bestScore = score;
                best = point;
            }
        }

        return bestScore >= 1 ? best : null;
    }

    private FocusPoint? Latest(FocusHold hold)
    {
        FocusPoint? latest = null;
        foreach (var point in _points)
        {
            if (point.Hold != hold)
                continue;
            if (latest is null || point.TouchedAt > latest.TouchedAt)
                latest = point;
        }

        return latest;
    }

    private static bool Shares(HashSet<string> left, HashSet<string> right)
    {
        foreach (var word in left)
        {
            if (right.Contains(word))
                return true;
        }

        return false;
    }

    private static HashSet<string> Words(string text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split(new[] { ' ', '\n', '\r', '\t', ',', '.', ';', ':', '?', '!', '"', '\'', '(', ')' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var word = raw.Trim().ToLowerInvariant();
            if (word.Length < 5 || StopWords.Contains(word))
                continue;
            set.Add(word);
        }

        return set;
    }

    private static bool IsNoise(string user)
    {
        var t = user.Trim();
        if (t.Length < 8)
            return true;
        return t.StartsWith("ok", StringComparison.OrdinalIgnoreCase)
               || t.StartsWith("okay", StringComparison.OrdinalIgnoreCase)
               || t.StartsWith("thanks", StringComparison.OrdinalIgnoreCase)
               || t.StartsWith("stop", StringComparison.OrdinalIgnoreCase)
               || t.StartsWith("wait", StringComparison.OrdinalIgnoreCase)
               || t.StartsWith("go ahead", StringComparison.OrdinalIgnoreCase)
               || t.StartsWith("yes", StringComparison.OrdinalIgnoreCase)
               || t.StartsWith("yeah", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCorrection(string user) =>
        user.Contains("isn't what you were", StringComparison.OrdinalIgnoreCase)
        || user.Contains("is not what you were", StringComparison.OrdinalIgnoreCase)
        || user.Contains("you were making", StringComparison.OrdinalIgnoreCase)
        || user.Contains("you were building", StringComparison.OrdinalIgnoreCase)
        || user.Contains("the main project", StringComparison.OrdinalIgnoreCase)
        || user.Contains("that was the project", StringComparison.OrdinalIgnoreCase);

    private static bool IsClosed(string user) =>
        user.Contains("finished", StringComparison.OrdinalIgnoreCase)
        || user.Contains("done with", StringComparison.OrdinalIgnoreCase)
        || user.Contains("we're done", StringComparison.OrdinalIgnoreCase)
        || user.Contains("we are done", StringComparison.OrdinalIgnoreCase)
        || user.Contains("no more", StringComparison.OrdinalIgnoreCase)
        || user.Contains("drop that", StringComparison.OrdinalIgnoreCase)
        || user.Contains("leave it", StringComparison.OrdinalIgnoreCase);

    private static bool IsNewThread(string user) =>
        user.Contains("another project", StringComparison.OrdinalIgnoreCase)
        || user.Contains("new project", StringComparison.OrdinalIgnoreCase)
        || user.Contains("separate project", StringComparison.OrdinalIgnoreCase)
        || user.Contains("also start", StringComparison.OrdinalIgnoreCase)
        || user.Contains("also build", StringComparison.OrdinalIgnoreCase);

    private static bool IsBriefAsk(string user)
    {
        var t = user.Trim();
        if (t.Length > 280)
            return false;
        return t.Contains('?')
               || t.StartsWith("what ", StringComparison.OrdinalIgnoreCase)
               || t.StartsWith("why ", StringComparison.OrdinalIgnoreCase)
               || t.StartsWith("how ", StringComparison.OrdinalIgnoreCase)
               || t.StartsWith("explain", StringComparison.OrdinalIgnoreCase)
               || t.StartsWith("where ", StringComparison.OrdinalIgnoreCase);
    }

    private static string NamedWork(string user)
    {
        foreach (var mark in new[] { "you were making ", "you were building ", "the main project is ", "another project", "new project" })
        {
            var at = user.IndexOf(mark, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
                continue;
            var slice = user[at..];
            if (mark is "another project" or "new project")
                slice = user;
            return OneLine(slice, 220);
        }

        return OneLine(user, 220);
    }

    private static string ClauseAfter(string user, params string[] marks)
    {
        foreach (var mark in marks)
        {
            var at = user.IndexOf(mark, StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
                return OneLine(user[(at + mark.Length)..], 220);
        }

        return string.Empty;
    }

    private static string FirstSentence(string? reply)
    {
        var text = (reply ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (text.Length == 0)
            return string.Empty;
        var stop = text.IndexOf(". ", StringComparison.Ordinal);
        if (stop is > 0 and < 160)
            text = text[..(stop + 1)];
        return OneLine(text, 160);
    }

    private static string OneLine(string text, int max)
    {
        var flat = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        while (flat.Contains("  ", StringComparison.Ordinal))
            flat = flat.Replace("  ", " ", StringComparison.Ordinal);
        if (flat.Length <= max)
            return flat;
        return flat[..max].TrimEnd() + "…";
    }
}

public enum FocusHold
{
    Standing,
    Brief
}

public sealed class FocusPoint
{
    public FocusHold Hold { get; set; }
    public string What { get; set; } = "";
    public string Now { get; set; } = "";
    public DateTimeOffset TouchedAt { get; set; }
}
