using System.Globalization;
using System.Text;

namespace SoulCore.Core;

/// <summary>
/// Local-time facts for the prompt [Now] block: date, weekday, clock, time of day,
/// configured zone, and how long since the last human turn.
/// </summary>
public static class NowClock
{
    public const string Marker = "[Now]";
    public const string DefaultTimeZoneId = "America/New_York";
    public const string WindowsEasternId = "Eastern Standard Time";

    /// <summary>
    /// Resolve an IANA or Windows zone id. Defaults to America/New_York, with a
    /// Windows Eastern fallback when IANA ids are unavailable.
    /// </summary>
    public static TimeZoneInfo ResolveTimeZone(string? configuredId)
    {
        var id = string.IsNullOrWhiteSpace(configuredId)
            ? DefaultTimeZoneId
            : configuredId.Trim();

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            if (id.Equals(DefaultTimeZoneId, StringComparison.OrdinalIgnoreCase)
                || id.Equals("US/Eastern", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(WindowsEasternId);
                }
                catch (Exception)
                {
                    /* fall through */
                }
            }

            return TimeZoneInfo.Local;
        }
    }

    public static DateTimeOffset ToLocal(DateTimeOffset utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(utc.ToUniversalTime(), zone);

    public static string TimeOfDayLabel(TimeSpan localTimeOfDay)
    {
        var hour = localTimeOfDay.Hours;
        if (hour is >= 5 and < 12)
            return "morning";
        if (hour is >= 12 and < 17)
            return "afternoon";
        if (hour is >= 17 and < 21)
            return "evening";
        return "night";
    }

    /// <summary>
    /// Human gap such as "3 hours ago (this afternoon)". Empty when there is no prior turn.
    /// </summary>
    public static string FormatGapSince(
        DateTimeOffset? lastHumanContactUtc,
        DateTimeOffset utcNow,
        TimeZoneInfo zone)
    {
        if (lastHumanContactUtc is null)
            return "no prior talk on record";

        var nowLocal = ToLocal(utcNow, zone);
        var thenLocal = ToLocal(lastHumanContactUtc.Value, zone);
        var gap = nowLocal - thenLocal;
        if (gap < TimeSpan.Zero)
            gap = TimeSpan.Zero;

        var age = FormatRelativeAge(gap);
        var when = DescribePriorMoment(thenLocal, nowLocal);
        return $"last talked {age} ({when})";
    }

    public static string FormatRelativeAge(TimeSpan age)
    {
        if (age.TotalSeconds < 45)
            return "just now";
        if (age.TotalMinutes < 2)
            return "a minute ago";
        if (age.TotalMinutes < 60)
            return $"{(int)age.TotalMinutes} minutes ago";
        if (age.TotalHours < 2)
            return "an hour ago";
        if (age.TotalHours < 24)
            return $"{(int)age.TotalHours} hours ago";
        if (age.TotalDays < 2)
            return "yesterday";
        if (age.TotalDays < 14)
            return $"{(int)age.TotalDays} days ago";
        if (age.TotalDays < 60)
            return $"{(int)(age.TotalDays / 7)} weeks ago";
        if (age.TotalDays < 365)
            return $"{(int)(age.TotalDays / 30)} months ago";
        return $"{(int)(age.TotalDays / 365)} years ago";
    }

    /// <summary>
    /// Memory line stamp: local clock + relative age, e.g.
    /// <c>Wed 3:42 PM (3 hours ago)</c>. Falls back to the raw stamp when unparsable.
    /// </summary>
    public static string FormatMemoryStamp(
        string? occurredAtUtc,
        DateTimeOffset utcNow,
        TimeZoneInfo zone)
    {
        if (string.IsNullOrWhiteSpace(occurredAtUtc))
            return string.Empty;

        if (!DateTimeOffset.TryParse(
                occurredAtUtc.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var utc))
            return occurredAtUtc.Trim();

        var local = ToLocal(utc, zone);
        var age = FormatRelativeAge(utcNow - utc);
        return local.ToString("ddd h:mm tt", CultureInfo.InvariantCulture) + " (" + age + ")";
    }

    public static string BuildNowBlock(
        DateTimeOffset utcNow,
        TimeZoneInfo zone,
        DateTimeOffset? lastHumanContactUtc,
        string? configuredZoneId = null)
    {
        var local = ToLocal(utcNow, zone);
        var zoneLabel = string.IsNullOrWhiteSpace(configuredZoneId)
            ? (string.IsNullOrWhiteSpace(zone.Id) ? DefaultTimeZoneId : zone.Id)
            : configuredZoneId.Trim();
        var tod = TimeOfDayLabel(local.TimeOfDay);
        var gap = FormatGapSince(lastHumanContactUtc, utcNow, zone);

        var sb = new StringBuilder(256);
        sb.Append(Marker).Append('\n');
        sb.Append("Local date: ").Append(local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("Weekday: ").Append(local.ToString("dddd", CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("Local time: ").Append(local.ToString("h:mm tt", CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("Time of day: ").Append(tod).Append('\n');
        sb.Append("Time zone: ").Append(zoneLabel).Append('\n');
        sb.Append("Since last human turn: ").Append(gap).Append('\n');
        sb.Append('\n');
        return sb.ToString();
    }

    public static string DescribePriorMoment(DateTimeOffset thenLocal, DateTimeOffset nowLocal)
    {
        var dayDelta = (nowLocal.Date - thenLocal.Date).Days;
        var tod = TimeOfDayLabel(thenLocal.TimeOfDay);
        if (dayDelta == 0)
            return "this " + tod;
        if (dayDelta == 1)
            return "yesterday " + tod;
        if (dayDelta < 7)
            return thenLocal.ToString("dddd", CultureInfo.InvariantCulture) + " " + tod;
        return thenLocal.ToString("MMM d", CultureInfo.InvariantCulture) + " " + tod;
    }
}
