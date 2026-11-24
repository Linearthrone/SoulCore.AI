using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SoulCore.Core;

/// <summary>
/// A private journal note Victoria chooses to keep, in her own words.
/// </summary>
public readonly record struct JournalNoteDraft(string Book, string Body, int? Exchange);

public static class JournalNote
{
    public static readonly string[] Books =
    {
        "feeling", "animation", "environment", "life_hacks", "thoughts", "wants", "dreams"
    };

    public static bool TryAccept(string? book, string? body, out string normalized, out string error)
    {
        normalized = "";
        var id = (book ?? "").Trim().ToLowerInvariant();
        if (!Books.Contains(id, StringComparer.Ordinal))
        {
            error = "unknown journal book";
            return false;
        }

        var text = (body ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (text.Length == 0 || FeelingJournalNote.IsScaffold(text))
        {
            error = "empty or machine status, not a journal note";
            return false;
        }

        if (id == "feeling")
            return TryAcceptFeeling(text, out normalized, out error);

        if (text.Length < 40)
        {
            error = "note is too thin to keep";
            return false;
        }

        if (text.Length > 1500)
            text = text[..1497].TrimEnd() + "…";
        if (text.StartsWith("Kayleigh said:", StringComparison.OrdinalIgnoreCase))
        {
            error = "a transcript is not the note";
            return false;
        }

        normalized = text;
        error = "";
        return true;
    }

    public static string ExchangeKey(string episode)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes((episode ?? "").Trim()));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }

    public static string ExchangeTag(string episode) => "exchange:" + ExchangeKey(episode);

    public static IReadOnlyList<JournalNoteDraft> ParseNotes(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Array.Empty<JournalNoteDraft>();
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start)
            return Array.Empty<JournalNoteDraft>();

        try
        {
            using var doc = JsonDocument.Parse(raw[start..(end + 1)]);
            if (!doc.RootElement.TryGetProperty("notes", out var notes)
                || notes.ValueKind != JsonValueKind.Array)
                return Array.Empty<JournalNoteDraft>();

            var list = new List<JournalNoteDraft>();
            foreach (var item in notes.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                var book = item.TryGetProperty("book", out var b) ? b.GetString() : null;
                var body = item.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() : null;
                int? exchange = null;
                if (item.TryGetProperty("exchange", out var ex) && ex.TryGetInt32(out var n))
                    exchange = n;
                if (!string.IsNullOrWhiteSpace(book) && !string.IsNullOrWhiteSpace(body))
                    list.Add(new JournalNoteDraft(book!, body!, exchange));
            }

            return list;
        }
        catch (JsonException)
        {
            return Array.Empty<JournalNoteDraft>();
        }
    }

    private static bool TryAcceptFeeling(string text, out string normalized, out string error)
    {
        normalized = "";
        var parts = text.Split("\n\n", 2, StringSplitOptions.None);
        if (parts.Length < 2)
        {
            error = "feeling needs the word, a blank line, then what is causing it";
            return false;
        }

        var word = parts[0].Trim();
        var cause = parts[1].Trim();
        if (!IsFeelingWord(word))
        {
            error = "the first line of a feeling note is the word for the feeling";
            return false;
        }

        if (cause.Length < 20
            || FeelingJournalNote.IsScaffold(cause)
            || cause.StartsWith("Kayleigh said:", StringComparison.OrdinalIgnoreCase))
        {
            error = "the cause has to be her own words about what is making her feel that way";
            return false;
        }

        normalized = word + "\n\n" + cause;
        error = "";
        return true;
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
}
