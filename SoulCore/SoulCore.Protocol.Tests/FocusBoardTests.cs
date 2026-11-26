using SoulCore.Core;

namespace SoulCore.Protocol.Tests;

public class FocusBoardTests
{
    private static readonly DateTimeOffset T = new(2026, 11, 26, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_part_does_not_replace_the_standing_thread()
    {
        var board = new FocusBoard();
        board.Note(
            "no that isn't what you were doing. you were making a sweeper program that checked websites for broken links and messed up images. that was the main project.",
            "You're right. The sweeper is the project.",
            T);
        board.Note(
            "go ahead",
            "The contrast checker. That's the one I'm on.",
            T.AddMinutes(10));

        var standing = Assert.Single(board.Points, p => p.Hold == FocusHold.Standing);
        Assert.Contains("sweeper", standing.What, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("contrast", standing.Now, StringComparison.OrdinalIgnoreCase);
        var rendered = board.Render(T.AddMinutes(10));
        Assert.Contains("Standing:", rendered, StringComparison.Ordinal);
        Assert.Contains("sweeper", rendered, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("In front of you:", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public void A_short_question_does_not_remove_the_standing_thread()
    {
        var board = new FocusBoard();
        board.Note(
            "you were making a sweeper program that checks websites.",
            "The sweeper is the project.",
            T);
        board.Note(
            "what is the folder name that you have this app in?",
            "The app folder is qa_sweeper.",
            T.AddMinutes(5));

        Assert.Single(board.Points, p => p.Hold == FocusHold.Standing);
        Assert.Single(board.Points, p => p.Hold == FocusHold.Brief);
        Assert.Contains("folder", board.Render(T.AddMinutes(5)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sweeper", board.Render(T.AddMinutes(5)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Another_project_is_kept_beside_the_standing_one()
    {
        var board = new FocusBoard();
        board.Note("you were making a sweeper program for websites.", "On it.", T);
        board.Note("also start another project: a small ledger api for the books.", "Opening the ledger.", T.AddHours(1));

        Assert.Equal(2, board.Points.Count(p => p.Hold == FocusHold.Standing));
        var text = board.Render(T.AddHours(1));
        Assert.Contains("sweeper", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ledger", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Finishing_one_thread_leaves_the_other()
    {
        var board = new FocusBoard();
        board.Note("you were making a sweeper program for websites.", "On it.", T);
        board.Note("also start another project: a small ledger api.", "Opening it.", T.AddHours(1));
        board.Note("we're done with the sweeper.", "Sweeper is closed.", T.AddHours(2));

        var left = Assert.Single(board.Points);
        Assert.Contains("ledger", left.What, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_brief_thread_expires()
    {
        var board = new FocusBoard();
        board.Note("you were making a sweeper program for websites.", "On it.", T);
        board.Note("where did the readme go?", "It is in the app folder.", T);
        Assert.Contains("readme", board.Render(T.AddHours(1)), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("readme", board.Render(T.Add(FocusBoard.BriefHold).AddMinutes(1)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sweeper", board.Render(T.Add(FocusBoard.BriefHold).AddMinutes(1)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_episode_from_memory_sets_the_thread()
    {
        var board = new FocusBoard();
        board.NoteEpisode(
            "Kayleigh said: you were making a sweeper program that checks websites.\nI replied: The sweeper is the project.\nI used: guest_shell",
            T);
        Assert.Contains("sweeper", Assert.Single(board.Points).What, StringComparison.OrdinalIgnoreCase);
    }
}
