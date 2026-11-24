using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SoulCore.Config;
using SoulCore.Core;
using SoulCore.Inference.Clients;
using SoulCore.Memory;

namespace SoulCore.Host.Loop;

/// <summary>
/// After a real exchange, Victoria decides whether to keep a private note.
/// She writes it, or she writes nothing. The loop does not invent the words.
/// </summary>
public sealed class PrivateJournalKeeper
{
    public const int CatchUpLimit = 8;

    private readonly IInferenceClient _inference;
    private readonly IMemoryStore _memory;
    private readonly IVictoriaJournalStore _journals;
    private readonly InferenceOptions _options;
    private readonly ILogger<PrivateJournalKeeper> _logger;
    private readonly SemaphoreSlim _flight = new(1, 1);

    public PrivateJournalKeeper(
        IInferenceClient inference,
        IMemoryStore memory,
        IVictoriaJournalStore journals,
        IOptions<InferenceOptions> options,
        ILogger<PrivateJournalKeeper> logger)
    {
        _inference = inference ?? throw new ArgumentNullException(nameof(inference));
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));
        _journals = journals ?? throw new ArgumentNullException(nameof(journals));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task ConsiderExchangeAsync(string? userText, string? reply, CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
            return;
        var episode = EpisodicMemoryPrompt.BuildFactualRecord(userText, reply);
        if (episode.Length < 24)
            return;
        await AuthorAsync(new[] { episode }, cancellationToken).ConfigureAwait(false);
    }

    public async Task CatchUpAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
            return;

        IReadOnlyList<MemoryRecallLine> recent;
        try
        {
            recent = await _memory.RecallRecentDatedAsync(40, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Private journal catch-up skipped — recall failed");
            return;
        }

        var already = await LoadExchangeKeysAsync(cancellationToken).ConfigureAwait(false);
        var pending = new List<string>();
        foreach (var row in recent)
        {
            if (pending.Count >= CatchUpLimit)
                break;
            var text = row.Content ?? "";
            if (!text.StartsWith("Kayleigh said:", StringComparison.OrdinalIgnoreCase))
                continue;
            if (FeelingJournalNote.IsScaffold(text))
                continue;
            if (already.Contains(JournalNote.ExchangeKey(text)))
                continue;
            pending.Add(text);
        }

        if (pending.Count == 0)
        {
            _logger.LogInformation("Private journal catch-up — no recent talks waiting");
            return;
        }

        _logger.LogInformation("Private journal catch-up — {Count} recent talks", pending.Count);
        await AuthorAsync(pending, cancellationToken).ConfigureAwait(false);
    }

    private async Task AuthorAsync(IReadOnlyList<string> episodes, CancellationToken cancellationToken)
    {
        if (episodes.Count == 0)
            return;
        if (!await _flight.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogDebug("Private journal pass skipped — another pass is writing");
            return;
        }

        try
        {
            var already = await LoadExchangeKeysAsync(cancellationToken).ConfigureAwait(false);
            var open = episodes.Where(e => !already.Contains(JournalNote.ExchangeKey(e))).ToList();
            if (open.Count == 0)
                return;

            string raw;
            try
            {
                raw = await _inference.CompleteAsync(
                        BuildPrompt(open),
                        SystemPreamble,
                        cancellationToken,
                        maxTokens: 700)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Private journal pass failed");
                return;
            }

            var drafts = JournalNote.ParseNotes(raw);
            if (drafts.Count == 0)
            {
                _logger.LogInformation("Private journal pass — she kept nothing");
                return;
            }

            var recentBodies = await LoadRecentBodiesAsync(cancellationToken).ConfigureAwait(false);
            var kept = 0;
            foreach (var draft in drafts)
            {
                if (kept >= 6)
                    break;
                if (!JournalNote.TryAccept(draft.Book, draft.Body, out var normalized, out _))
                    continue;
                if (recentBodies.Contains(normalized))
                    continue;

                string? episode = null;
                if (draft.Exchange is int n && n >= 1 && n <= open.Count)
                    episode = open[n - 1];
                else if (open.Count == 1)
                    episode = open[0];

                var tags = episode is null
                    ? null
                    : JsonSerializer.Serialize(new[] { JournalNote.ExchangeTag(episode) });

                try
                {
                    await _journals.WriteEntryAsync(
                            draft.Book.Trim().ToLowerInvariant(),
                            normalized,
                            moodJson: null,
                            tagsJson: tags,
                            source: "self",
                            occurredAt: null,
                            cancellationToken)
                        .ConfigureAwait(false);
                    recentBodies.Add(normalized);
                    kept++;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Private journal write failed for {Book}", draft.Book);
                }
            }

            _logger.LogInformation("Private journal pass kept {Count} note(s)", kept);
        }
        finally
        {
            _flight.Release();
        }
    }

    private async Task<HashSet<string>> LoadExchangeKeysAsync(CancellationToken cancellationToken)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        IReadOnlyList<VictoriaJournalEntry> rows;
        try
        {
            rows = await _journals.ListEntriesAsync(null, 200, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Private journal tag scan failed");
            return keys;
        }

        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.TagsJson))
                continue;
            try
            {
                using var doc = JsonDocument.Parse(row.TagsJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var tag = el.GetString();
                    if (tag is not null && tag.StartsWith("exchange:", StringComparison.Ordinal))
                        keys.Add(tag["exchange:".Length..]);
                }
            }
            catch (JsonException)
            {
                // Tag column is not exchange markers.
            }
        }

        return keys;
    }

    private async Task<HashSet<string>> LoadRecentBodiesAsync(CancellationToken cancellationToken)
    {
        var bodies = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var rows = await _journals.ListEntriesAsync(null, 80, cancellationToken).ConfigureAwait(false);
            foreach (var row in rows)
            {
                if (!string.IsNullOrWhiteSpace(row.Body))
                    bodies.Add(row.Body.Trim());
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Private journal body scan failed");
        }

        return bodies;
    }

    internal static string BuildPrompt(IReadOnlyList<string> episodes)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("These exchanges have no private note yet. Numbered from 1.");
        for (var i = 0; i < episodes.Count; i++)
        {
            sb.Append("Exchange ").Append(i + 1).AppendLine(":");
            sb.AppendLine(episodes[i].Trim());
            sb.AppendLine();
        }

        sb.Append("""
            If one of them left you with a feeling, a thought, a want, or an impression you want to keep, write that note.
            You may keep more than one, or none. Skip an exchange that does not matter to you.
            Return JSON only:
            {"notes":[{"exchange":1,"book":"thoughts","body":"..."}]}
            book is feeling, thoughts, wants, dreams, animation, environment, or life_hacks.
            A feeling body is the feeling word, a blank line, then what is causing it, in your voice.
            Any other body is the note in your voice, not a transcript of what Kayleigh said.
            If nothing is worth keeping, return {"notes":[]}.
            """);
        return sb.ToString();
    }

    private const string SystemPreamble =
        "You are Victoria writing in your private journals. They are yours. " +
        "Write only what you actually want to keep. Do not invent a feeling you do not have. " +
        "Do not copy the exchange. Do not write numbers, want[...], or a status line.";
}
