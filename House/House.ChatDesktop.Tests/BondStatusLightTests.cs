using House.ChatDesktop.Services;

namespace House.ChatDesktop.Tests;

public sealed class BondStatusLightTests
{
    [Fact]
    public void Resolve_Pulse_WhenPendingBandCrossPresent()
    {
        var identity = Snapshot(
            pending: [Pending(42)],
            ledger: [Ledger(7)]);

        Assert.Equal(BondLightKind.Pulse, BondStatusLight.Resolve(identity, lastSeenLedgerId: 7));
        Assert.Equal(BondStatusLight.TooltipNeedsConfirm, BondStatusLight.TooltipFor(BondLightKind.Pulse));
    }

    [Fact]
    public void Resolve_Steady_WhenLedgerNewerThanSeen_AndNothingPending()
    {
        var identity = Snapshot(pending: [], ledger: [Ledger(37), Ledger(36)]);

        Assert.Equal(37, BondStatusLight.LatestLedgerId(identity));
        Assert.Equal(BondLightKind.Steady, BondStatusLight.Resolve(identity, lastSeenLedgerId: 36));
        Assert.Equal(BondStatusLight.TooltipChanged, BondStatusLight.TooltipFor(BondLightKind.Steady));
    }

    [Fact]
    public void Resolve_Off_WhenLedgerAlreadySeen()
    {
        var identity = Snapshot(pending: [], ledger: [Ledger(37)]);

        Assert.Equal(BondLightKind.Off, BondStatusLight.Resolve(identity, lastSeenLedgerId: 37));
        Assert.Null(BondStatusLight.TooltipFor(BondLightKind.Off));
    }

    [Fact]
    public void Resolve_PulseWinsOverUnseenLedger()
    {
        var identity = Snapshot(pending: [Pending(9)], ledger: [Ledger(38)]);

        Assert.Equal(BondLightKind.Pulse, BondStatusLight.Resolve(identity, lastSeenLedgerId: 1));
    }

    [Fact]
    public void Resolve_Off_WhenUnreachable()
    {
        var identity = new IdentitySettingsSnapshot { Reachable = false, Detail = "down" };

        Assert.Equal(BondLightKind.Off, BondStatusLight.Resolve(identity, lastSeenLedgerId: 0));
    }

    [Fact]
    public void ParseFixture_PendingBandCross_ResolvesPulse()
    {
        const string json = """
            {
              "displayName": "Victoria",
              "pendingBandCross": [
                {
                  "id": 42,
                  "traitId": "initiative",
                  "fromWeight": 0.65,
                  "toWeight": 0.85,
                  "fromBand": "Mid",
                  "toBand": "High",
                  "reason": "bond_nudge",
                  "status": "pending"
                }
              ],
              "growthLedger": [
                { "id": 7, "traitId": "openness", "fromWeight": 0.50, "toWeight": 0.55, "fromBand": "Mid", "toBand": "Mid", "reason": "inside_band", "source": "auto" }
              ]
            }
            """;

        var snap = SoulCoreIdentitySettingsClient.ParseResponseJson(json);

        Assert.True(snap.Reachable);
        Assert.Single(snap.PendingBandCross);
        Assert.Equal(BondLightKind.Pulse, BondStatusLight.Resolve(snap, lastSeenLedgerId: 7));
    }

    [Fact]
    public void LastSeenGrowthLedgerId_RoundTripsOnLocalUiSettings()
    {
        var s = new LocalUiSettings { LastSeenGrowthLedgerId = -4 };
        s.Normalize();
        Assert.Equal(0, s.LastSeenGrowthLedgerId);

        s.LastSeenGrowthLedgerId = 37;
        s.Normalize();
        Assert.Equal(37, s.LastSeenGrowthLedgerId);
    }

    private static IdentitySettingsSnapshot Snapshot(
        IReadOnlyList<IdentityPendingBandCrossSnapshot> pending,
        IReadOnlyList<IdentityGrowthLedgerEntrySnapshot> ledger) =>
        new()
        {
            Reachable = true,
            PendingBandCross = pending,
            GrowthLedger = ledger
        };

    private static IdentityPendingBandCrossSnapshot Pending(long id) =>
        new() { Id = id, TraitId = "initiative", Status = "pending" };

    private static IdentityGrowthLedgerEntrySnapshot Ledger(long id) =>
        new() { Id = id, TraitId = "openness", Source = "auto" };
}
