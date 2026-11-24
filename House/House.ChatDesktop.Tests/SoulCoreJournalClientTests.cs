using House.ChatDesktop.Services;

namespace House.ChatDesktop.Tests;

public class SoulCoreJournalClientTests
{
    [Fact]
    public void JournalBookRow_Line_IncludesIdAndTitle()
    {
        var row = new JournalBookRow
        {
            Id = "thoughts",
            Title = "Thoughts",
            Purpose = "Private reflections"
        };

        Assert.Equal("Thoughts (thoughts)", row.Line);
        Assert.Contains("thoughts", row.Line, StringComparison.Ordinal);
    }

    [Fact]
    public void JournalEntryRow_Line_PrefersOccurredAtPreview()
    {
        var row = new JournalEntryRow
        {
            Id = 1,
            BookId = "thoughts",
            Body = "A quiet presence note for the desk.",
            OccurredAt = "2026-11-17T12:00:00.000Z",
            CreatedAt = "2026-11-17T12:01:00.000Z"
        };

        Assert.StartsWith("2026-11-17T12:00:00.000Z — ", row.Line, StringComparison.Ordinal);
        Assert.Contains("quiet presence", row.Line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FeelingEntry_ShowsTheWordAndNotTheMachineDump()
    {
        var row = new JournalEntryRow
        {
            Id = 34036,
            BookId = "feeling",
            Source = "self",
            OccurredAt = "2026-11-23T14:04:18.661Z",
            TagsJson = "[\"soul-loop\",\"reflection\"]",
            Body =
                "In this moment I feel content (v=0.34, a=0.40). want[recall]: recall the recent thread " +
                "and weave it into presence (holding 3 recent beats) (emotion=content v=0.34 a=0.40 d=0.44 f=0.70); " +
                "recent=[Reflection] I am feeling content (v=0.34, a=0.40). want[recall]: recall the rec… (+2 more)"
        };

        Assert.Equal("content", FeelingJournalDisplay.Reading(row.Body));
        Assert.Equal("content", row.Line);
        Assert.DoesNotContain("want[", row.Line, StringComparison.Ordinal);
        Assert.DoesNotContain("34036", row.Line, StringComparison.Ordinal);
        Assert.DoesNotContain("soul-loop", row.Line, StringComparison.Ordinal);
    }

    [Fact]
    public void FeelingEntry_ShowsLabelThenCause()
    {
        var row = new JournalEntryRow
        {
            BookId = "feeling",
            Body = "content\n\nKayleigh said: the journal should say why."
        };

        Assert.Equal(
            "content\n\nKayleigh said: the journal should say why.",
            FeelingJournalDisplay.Reading(row.Body));
        Assert.Equal("content Kayleigh said: the journal should say why.", row.Line);
    }

    [Fact]
    public void ResearchSubjectRow_DoesNotModelPrivateJournalBooks()
    {
        // Research papers stay on ResearchSubjectRow / ResearchPaperRow — no journal book id field.
        var subject = new ResearchSubjectRow
        {
            Id = 9,
            Title = "Neural interfaces",
            Summary = "hobby subject",
            PaperCount = 1
        };
        Assert.DoesNotContain("thoughts", subject.Line, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(typeof(long), subject.Id.GetType());
    }
}
