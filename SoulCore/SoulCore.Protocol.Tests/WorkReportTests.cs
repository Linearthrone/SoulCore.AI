using SoulCore.Inference.Presence;

namespace SoulCore.Protocol.Tests;

public class WorkReportTests
{
    [Fact]
    public void Short_chat_stays_in_chat()
    {
        Assert.False(WorkReport.ShouldFile("The check passed.", wrotePaper: false, usedTools: true));
    }

    [Fact]
    public void Long_tool_reply_is_filed_unless_she_already_wrote_the_paper()
    {
        var diary = new string('x', WorkReport.FileAtChars);
        Assert.True(WorkReport.ShouldFile(diary, wrotePaper: false, usedTools: true));
        Assert.False(WorkReport.ShouldFile(diary, wrotePaper: true, usedTools: true));
        Assert.False(WorkReport.ShouldFile(diary, wrotePaper: false, usedTools: false));
    }

    [Fact]
    public void Chat_summary_names_the_report_and_keeps_the_lead()
    {
        var reply = "The sweeper works.\n\n" + new string('y', 2000);
        var summary = WorkReport.ChatSummary(reply, "Website QA Sweeper", "The sweeper works.", 9);
        Assert.StartsWith("The sweeper works.", summary, StringComparison.Ordinal);
        Assert.Contains("paper 9", summary, StringComparison.Ordinal);
        Assert.Contains("Website QA Sweeper", summary, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('y', 80), summary, StringComparison.Ordinal);
    }
}
