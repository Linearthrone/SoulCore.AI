using SoulCore.Core;

namespace SoulCore.Protocol.Tests;

public class NowClockTests
{
    private static readonly TimeZoneInfo Eastern =
        NowClock.ResolveTimeZone("America/New_York");

    [Fact]
    public void BuildNowBlock_IncludesLocalClockAndGap()
    {
        var utcNow = new DateTimeOffset(2026, 12, 30, 20, 30, 0, TimeSpan.Zero); // 3:30 PM Eastern
        var last = utcNow.AddHours(-3);
        var block = NowClock.BuildNowBlock(utcNow, Eastern, last, "America/New_York");

        Assert.Contains(NowClock.Marker, block, StringComparison.Ordinal);
        Assert.Contains("Local date: 2026-12-30", block, StringComparison.Ordinal);
        Assert.Contains("Weekday: Wednesday", block, StringComparison.Ordinal);
        Assert.Contains("Local time: 3:30 PM", block, StringComparison.Ordinal);
        Assert.Contains("Time of day: afternoon", block, StringComparison.Ordinal);
        Assert.Contains("Time zone: America/New_York", block, StringComparison.Ordinal);
        Assert.Contains("last talked 3 hours ago (this afternoon)", block, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5, "morning")]
    [InlineData(12, "afternoon")]
    [InlineData(18, "evening")]
    [InlineData(23, "night")]
    public void TimeOfDayLabel_BucketsHours(int hour, string expected) =>
        Assert.Equal(expected, NowClock.TimeOfDayLabel(TimeSpan.FromHours(hour)));

    [Fact]
    public void FormatMemoryStamp_UsesLocalTimeAndRelativeAge()
    {
        var utcNow = new DateTimeOffset(2026, 11, 19, 18, 0, 0, TimeSpan.Zero);
        var stamp = NowClock.FormatMemoryStamp(
            "2026-11-19T08:00:00.000Z",
            utcNow,
            Eastern);

        Assert.Equal("Thu 3:00 AM (10 hours ago)", stamp);
    }

    [Fact]
    public void ResolveTimeZone_DefaultsToEastern()
    {
        var zone = NowClock.ResolveTimeZone(null);
        Assert.True(
            zone.Id.Equals("America/New_York", StringComparison.OrdinalIgnoreCase)
            || zone.Id.Equals("Eastern Standard Time", StringComparison.OrdinalIgnoreCase)
            || zone.GetUtcOffset(DateTimeOffset.UtcNow) == Eastern.GetUtcOffset(DateTimeOffset.UtcNow));
    }
}
