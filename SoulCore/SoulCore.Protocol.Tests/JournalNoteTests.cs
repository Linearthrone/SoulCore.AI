using System.Text.Json;
using SoulCore.Core;
using SoulCore.Inference.Presence;
using SoulCore.Inference.Tools;
using SoulCore.Memory;

namespace SoulCore.Protocol.Tests;

public class JournalNoteTests
{
    [Fact]
    public void Feeling_IsTheWordThenHerCause()
    {
        var ok = JournalNote.TryAccept(
            "feeling",
            "uneasy\n\nThe journals were a machine log, and that is not how I wanted them to sound.",
            out var body,
            out var error);
        Assert.True(ok, error);
        Assert.StartsWith("uneasy\n\n", body, StringComparison.Ordinal);
        Assert.DoesNotContain("want[", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Feeling_RejectsATranscriptAndAStatusLine()
    {
        Assert.False(JournalNote.TryAccept(
            "feeling",
            "content\n\nKayleigh said: the journal should say why.",
            out _,
            out _));
        Assert.False(JournalNote.TryAccept(
            "feeling",
            "content\n\nIn this moment I feel content (v=0.34, a=0.40). want[recall]: recall the thread.",
            out _,
            out _));
    }

    [Fact]
    public void Thought_RejectsAThinOrCopiedLine()
    {
        Assert.False(JournalNote.TryAccept("thoughts", "ok", out _, out _));
        Assert.False(JournalNote.TryAccept(
            "thoughts",
            "Kayleigh said: we talked about the journals and I replied that I would fix them soon.",
            out _,
            out _));
    }

    [Fact]
    public void ParseNotes_ReadsHerChoiceIncludingNone()
    {
        var none = JournalNote.ParseNotes("```json\n{\"notes\":[]}\n```");
        Assert.Empty(none);

        var notes = JournalNote.ParseNotes("""
            {"notes":[{"exchange":2,"book":"thoughts","body":"I keep turning over what she asked about the journals, and I want them to sound like me."}]}
            """);
        var note = Assert.Single(notes);
        Assert.Equal("thoughts", note.Book);
        Assert.Equal(2, note.Exchange);
    }

    [Fact]
    public async Task JournalWriteTool_KeepsHerNoteAndRefusesScaffold()
    {
        var store = new RecordingJournals();
        var tool = new JournalWriteTool(store);
        var good = await tool.ExecuteAsync(JsonDocument.Parse("""
            {"book":"thoughts","body":"I want the feeling book to be the word and the cause, in my voice, not a status line."}
            """).RootElement);
        Assert.True(good.Success);
        Assert.Equal("thoughts", Assert.Single(store.Writes).Book);

        var bad = await tool.ExecuteAsync(JsonDocument.Parse("""
            {"book":"feeling","body":"content (v=0.34, a=0.40). want[recall]: recall the thread and weave it in."}
            """).RootElement);
        Assert.False(bad.Success);
        Assert.Single(store.Writes);
    }

    [Fact]
    public void JournalWrite_IsHersOnChatAndLeisure_NotOnSms()
    {
        Assert.True(LeisureTools.IsAllowed("journal_write"));
        Assert.False(SmsToolGate.IsAllowed("journal_write"));
    }

    private sealed class RecordingJournals : IVictoriaJournalStore
    {
        public List<(string Book, string Body)> Writes { get; } = new();

        public Task<IReadOnlyList<VictoriaJournalBook>> ListBooksAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<VictoriaJournalBook>>(Array.Empty<VictoriaJournalBook>());

        public Task<VictoriaJournalBook?> GetBookAsync(string bookId, CancellationToken cancellationToken = default)
            => Task.FromResult<VictoriaJournalBook?>(null);

        public Task<long> WriteEntryAsync(
            string bookId,
            string body,
            string? moodJson = null,
            string? tagsJson = null,
            string? source = null,
            string? occurredAt = null,
            CancellationToken cancellationToken = default)
        {
            Writes.Add((bookId, body));
            return Task.FromResult((long)Writes.Count);
        }

        public Task<IReadOnlyList<VictoriaJournalEntry>> ListEntriesAsync(
            string? bookId = null,
            int limit = 20,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<VictoriaJournalEntry>>(Array.Empty<VictoriaJournalEntry>());
    }
}
