using SoulCore.Core;
using SoulCore.Inference.Presence;

namespace SoulCore.Protocol.Tests;

public class WakeContinuityTests
{
    [Fact]
    public void BuildLeftOffBlock_EmptyTail_IsEmpty()
    {
        Assert.Equal(string.Empty, WakeContinuity.BuildLeftOffBlock(Array.Empty<WakeContinuity.ExchangeLine>()));
    }

    [Fact]
    public void BuildLeftOffBlock_QuotesTheLatestExchange_NotAnOlderLesson()
    {
        var lines = new[]
        {
            new WakeContinuity.ExchangeLine("user", "open BE101 week 7", "2026-10-13T05:00:00Z"),
            new WakeContinuity.ExchangeLine("assistant", "BE101 week 7 is open.", "2026-10-13T05:01:00Z"),
            new WakeContinuity.ExchangeLine("user", "did you finish the video yet?", "2026-10-25T15:08:41Z"),
            new WakeContinuity.ExchangeLine("assistant", "I am watching the Tree Stories video.", "2026-10-25T15:10:11Z")
        };

        var now = new DateTimeOffset(2026, 10, 25, 18, 10, 11, TimeSpan.Zero);
        var zone = NowClock.ResolveTimeZone("America/New_York");
        var block = WakeContinuity.BuildLeftOffBlock(lines, now, zone);

        Assert.StartsWith("[Where we left off]", block, StringComparison.Ordinal);
        Assert.Contains("do not start as a beginner", block, StringComparison.Ordinal);
        Assert.Contains("Last exchange: Sun 11:10 AM (3 hours ago)", block, StringComparison.Ordinal);
        Assert.Contains("Kayleigh: did you finish the video yet?", block, StringComparison.Ordinal);
        Assert.Contains("Victoria: I am watching the Tree Stories video.", block, StringComparison.Ordinal);
        Assert.DoesNotContain("BE101", block, StringComparison.Ordinal);
        Assert.DoesNotContain("2026-10-25T15:10:11Z", block, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildLeftOffBlock_TruncatesALongReply()
    {
        var lines = new[]
        {
            new WakeContinuity.ExchangeLine("user", "continue", "2026-10-25T15:00:00Z"),
            new WakeContinuity.ExchangeLine("assistant", new string('v', WakeContinuity.LineCharLimit + 40), "2026-10-25T15:01:00Z")
        };

        var block = WakeContinuity.BuildLeftOffBlock(lines);
        var victoria = block.Split("Victoria: ", 2)[1].TrimEnd();

        Assert.Equal(WakeContinuity.LineCharLimit, victoria.Length);
    }

    [Fact]
    public void BuildLastLessonBlock_SurfacesSqlLesson_AfterMailAndProactiveResidue()
    {
        var lines = new[]
        {
            new WakeContinuity.ExchangeLine(
                "user",
                "the next course is BE103, databases",
                "2026-12-15T18:00:00Z"),
            new WakeContinuity.ExchangeLine(
                "assistant",
                "Looking at the Maestro SQL lesson. The SELECT check is on screen.",
                "2026-12-16T16:40:00Z"),
            new WakeContinuity.ExchangeLine(
                "user",
                "clean up my inbox",
                "2026-12-20T12:10:00Z"),
            new WakeContinuity.ExchangeLine(
                "assistant",
                "Which lesson should I start? Name the first exercise.",
                "2026-12-20T12:37:00Z")
        };

        var block = WakeContinuity.BuildLastLessonBlock(
            lines,
            WorkContinuation.LooksLikeCurrentLessonThread);

        Assert.StartsWith("[Last lesson]", block, StringComparison.Ordinal);
        Assert.Contains("BE103", block, StringComparison.Ordinal);
        Assert.Contains("Maestro SQL lesson", block, StringComparison.Ordinal);
        Assert.Contains("Do not ask Kayleigh which lesson or what is first", block, StringComparison.Ordinal);
        Assert.DoesNotContain("clean up my inbox", block, StringComparison.Ordinal);
        Assert.DoesNotContain("Name the first exercise", block, StringComparison.Ordinal);
    }
}
