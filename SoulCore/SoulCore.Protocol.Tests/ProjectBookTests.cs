using SoulCore.Host.Voice;
using SoulCore.Inference.Presence;
using SoulCore.Memory;
using SoulCore.Memory.Repositories;

namespace SoulCore.Protocol.Tests;

public class ProjectBookTests
{
    [Fact]
    public void A_question_stays_in_chat_even_when_the_answer_is_long()
    {
        var answer =
            "Yes. I can open the Unreal editor on the guest and live-code against the running session. "
            + new string('x', 2000);
        Assert.False(ProjectBook.ShouldRecord(answer, projectWork: false));
        Assert.Equal(answer, ProjectBook.ChatText(answer, continuing: false));
        Assert.DoesNotContain("neural interfaces", ProjectBook.TitleFor(null, "Can you connect to Unreal and live code?"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Project_work_is_copied_into_its_own_book_and_the_chat_text_stays_whole()
    {
        var answer = "I connected to the editor and the live-coding bridge is up. " + new string('y', 1600);
        Assert.True(ProjectBook.ShouldRecord(answer, ProjectBook.IsProjectWork(usedWorkTools: true, assignmentOpen: false)));
        Assert.Equal(answer, ProjectBook.ChatText(answer, continuing: false));
        Assert.StartsWith("Can you connect to Unreal", ProjectBook.TitleFor(null, "Can you connect to Unreal and live code?"), StringComparison.Ordinal);
    }

    [Fact]
    public void Assignment_names_the_book_and_status_lines_are_not_entries()
    {
        Assert.Equal("Unreal live coding", ProjectBook.TitleFor("Unreal live coding", "go ahead"));
        Assert.False(ProjectBook.ShouldRecord(WorkContinuation.EmptyAfterToolsLine, projectWork: true));
        Assert.False(ProjectBook.ShouldRecord("The check passed.", projectWork: true));
    }

    [Fact]
    public void Chat_guidance_keeps_the_whole_answer_in_chat()
    {
        var block = SonioxSpeechText.SpeechFormatGuidanceBlock;
        Assert.Contains("Write the whole answer there", block, StringComparison.Ordinal);
        Assert.Contains("project's book", block, StringComparison.Ordinal);
        Assert.DoesNotContain("short summary", block, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("The rest is in", block, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Entries_land_on_the_named_book_not_another_subject()
    {
        var path = Path.Combine(Path.GetTempPath(), $"soulcore-project-book-{Guid.NewGuid():N}.db");
        try
        {
            using var session = new SqliteMemorySession(path);
            IVictoriaResearchStore research = new SqliteVictoriaResearchRepository(session);
            await research.OpenOrCreateSubjectAsync("neural interfaces", "Self-started R&R thread");

            IVictoriaProjectBookStore books = new SqliteVictoriaProjectBookRepository(session);
            var body = "I opened the Unreal session and the bridge answered. " + new string('z', 800);
            var entry = await books.AppendAsync(
                "Can you connect to Unreal and live code?",
                null,
                body,
                "guest_shell");

            Assert.Equal(body, entry.Body);
            var listed = await books.ListBooksAsync();
            var book = Assert.Single(listed);
            Assert.DoesNotContain("neural", book.Title, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, book.EntryCount);

            var again = await books.AppendAsync(book.Title, "live coding", "Second pass. The viewport is up and I can see the actor.", "guest_read_file");
            Assert.Equal(book.Id, again.BookId);
            var entries = await books.ListEntriesAsync(book.Id);
            Assert.Equal(2, entries.Count);

            var subjects = await research.ListSubjectsAsync();
            Assert.All(subjects, s => Assert.Equal(0, s.PaperCount));
        }
        finally
        {
            try { File.Delete(path); } catch { /* best-effort */ }
        }
    }
}
