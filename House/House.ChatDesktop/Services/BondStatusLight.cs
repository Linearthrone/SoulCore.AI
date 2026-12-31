namespace House.ChatDesktop.Services;

/// <summary>Presence V-button bond light: off, steady unread ledger, or pulse pending confirm.</summary>
internal enum BondLightKind
{
    Off,
    Steady,
    Pulse
}

/// <summary>
/// TASK-20261220-235 — resolve the Presence bond light from GET /settings/identity.
/// Pulse wins over steady. The client never writes growth; it only compares ledger ids.
/// </summary>
internal static class BondStatusLight
{
    public const string TooltipChanged = "Bond changed";
    public const string TooltipNeedsConfirm = "Bond needs confirm";
    public const string FixtureEnvName = "HOUSE_BOND_LIGHT_FIXTURE";

    public static long LatestLedgerId(IdentitySettingsSnapshot? identity)
    {
        if (identity is null || identity.GrowthLedger.Count == 0)
            return 0;

        var latest = 0L;
        foreach (var row in identity.GrowthLedger)
        {
            if (row.Id > latest)
                latest = row.Id;
        }

        return latest;
    }

    public static BondLightKind Resolve(IdentitySettingsSnapshot? identity, long lastSeenLedgerId)
    {
        if (TryFixtureOverride(out var fixture))
            return fixture;

        if (identity is null || !identity.Reachable)
            return BondLightKind.Off;

        if (identity.PendingBandCross.Count > 0)
            return BondLightKind.Pulse;

        var latest = LatestLedgerId(identity);
        if (latest > lastSeenLedgerId)
            return BondLightKind.Steady;

        return BondLightKind.Off;
    }

    public static string? TooltipFor(BondLightKind kind) => kind switch
    {
        BondLightKind.Off => null,
        BondLightKind.Steady => TooltipChanged,
        BondLightKind.Pulse => TooltipNeedsConfirm,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    /// <summary>
    /// Evidence-only override. Live Host pending cannot be forced from ChatDesktop.
    /// Values: <c>off</c>, <c>steady</c>, <c>pulse</c>. Unset → live identity.
    /// </summary>
    public static bool TryFixtureOverride(out BondLightKind kind)
    {
        kind = BondLightKind.Off;
        var raw = Environment.GetEnvironmentVariable(FixtureEnvName);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        switch (raw.Trim().ToLowerInvariant())
        {
            case "off":
                kind = BondLightKind.Off;
                return true;
            case "steady":
                kind = BondLightKind.Steady;
                return true;
            case "pulse":
                kind = BondLightKind.Pulse;
                return true;
            default:
                return false;
        }
    }
}
