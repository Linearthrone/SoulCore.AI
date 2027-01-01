using SoulCore.Inference.Tools.Desktop;
using SoulCore.Inference.Tooling;

namespace SoulCore.Protocol.Tests;

public class FailsafeTests
{
    [Fact]
    public void ChordDetector_DefaultCtrlAltPause_TripsOnTrigger()
    {
        var d = new FailsafeChordDetector();
        d.Configure(null);
        var trips = 0;
        d.Tripped += () => trips++;

        Assert.False(d.ApplyKey(FailsafeChordDetector.VkLControl, keyDown: true, injected: false));
        Assert.False(d.ApplyKey(FailsafeChordDetector.VkLMenu, keyDown: true, injected: false));
        Assert.True(d.ApplyKey(FailsafeChordDetector.VkPause, keyDown: true, injected: false));
        Assert.Equal(1, trips);

        // Holding the same chord does not re-fire until Pause is released.
        Assert.False(d.ApplyKey(FailsafeChordDetector.VkPause, keyDown: true, injected: false));
        Assert.Equal(1, trips);
    }

    [Fact]
    public void ChordDetector_IgnoresInjectedKeys()
    {
        var d = new FailsafeChordDetector();
        d.Configure("Ctrl+Alt+Pause");
        var trips = 0;
        d.Tripped += () => trips++;

        d.ApplyKey(FailsafeChordDetector.VkLControl, true, injected: true);
        d.ApplyKey(FailsafeChordDetector.VkLMenu, true, injected: true);
        Assert.False(d.ApplyKey(FailsafeChordDetector.VkPause, true, injected: true));
        Assert.Equal(0, trips);
    }

    [Fact]
    public void ChordDetector_RejectsExtraModifier()
    {
        var d = new FailsafeChordDetector();
        d.Configure("Ctrl+Alt+Pause");
        d.ApplyKey(FailsafeChordDetector.VkLControl, true, false);
        d.ApplyKey(FailsafeChordDetector.VkLMenu, true, false);
        d.ApplyKey(FailsafeChordDetector.VkLShift, true, false);
        Assert.False(d.ApplyKey(FailsafeChordDetector.VkPause, true, false));
    }

    [Fact]
    public void CornerDetector_TripsAfterDwell_IgnoresInjectedAndPark()
    {
        var d = new FailsafeCornerDetector { DwellMs = 100, SlackPx = 8 };
        var trips = 0;
        d.Tripped += () => trips++;
        var t0 = DateTimeOffset.Parse("2027-01-01T00:00:00Z");

        Assert.False(d.Observe(0, 0, 0, 0, 1920, 1080, t0, injected: true, hostPointerParkActive: false));
        Assert.False(d.Observe(0, 0, 0, 0, 1920, 1080, t0, injected: false, hostPointerParkActive: true));
        Assert.False(d.Observe(0, 0, 0, 0, 1920, 1080, t0, injected: false, hostPointerParkActive: false));
        Assert.True(d.Observe(0, 0, 0, 0, 1920, 1080, t0.AddMilliseconds(120), injected: false, hostPointerParkActive: false));
        Assert.Equal(1, trips);
        Assert.False(d.Observe(0, 0, 0, 0, 1920, 1080, t0.AddMilliseconds(200), injected: false, hostPointerParkActive: false));
        Assert.Equal(1, trips);
    }

    [Fact]
    public void CornerDetector_ResolveCorner_VirtualScreenAware()
    {
        // Second monitor extending left of primary (negative origin).
        Assert.Equal(
            FailsafeCornerDetector.Corner.TopLeft,
            FailsafeCornerDetector.ResolveCorner(-1910, 5, -1920, 0, 3840, 1080, slackPx: 16));
        Assert.Equal(
            FailsafeCornerDetector.Corner.BottomRight,
            FailsafeCornerDetector.ResolveCorner(1915, 1075, -1920, 0, 3840, 1080, slackPx: 16));
        Assert.Null(FailsafeCornerDetector.ResolveCorner(100, 100, -1920, 0, 3840, 1080, slackPx: 8));
    }

    [Fact]
    public void FailsafeState_TripIdempotent_StickyPersist_AndReset()
    {
        var path = Path.Combine(Path.GetTempPath(), "soulcore-failsafe-test-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var a = new FailsafeState(path);
            Assert.False(a.IsTripped);
            Assert.True(a.Trip("panic-chord"));
            Assert.False(a.Trip("again"));
            Assert.True(a.IsTripped);
            Assert.Equal("panic-chord", a.Reason);

            var b = new FailsafeState(path);
            Assert.True(b.IsTripped);
            Assert.Equal("panic-chord", b.Reason);
            var notice = b.ConsumePromptNotice();
            Assert.Contains("[Failsafe]", notice, StringComparison.Ordinal);
            Assert.Null(b.ConsumePromptNotice());

            Assert.True(b.Reset());
            Assert.False(b.Reset());
            Assert.False(b.IsTripped);

            var c = new FailsafeState(path);
            Assert.False(c.IsTripped);
        }
        finally
        {
            try { File.Delete(path); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void DesktopTools_RefuseWhileFailsafeTripped()
    {
        var path = Path.Combine(Path.GetTempPath(), "soulcore-failsafe-gate-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var state = new FailsafeState(path);
            Assert.True(state.Trip("corner-kill"));
            var gate = new ComputerControlGate(allowDesktopCapture: true, allowComputerControl: true, failsafe: state);
            Assert.True(gate.IsFailsafeTripped);
            Assert.False(gate.AllowComputerControl);

            gate.SetAllowComputerControl(true);
            Assert.False(gate.AllowComputerControl);

            var refuse = DesktopToolGate.RefuseControl(gate);
            Assert.False(refuse.Success);
            Assert.Equal(DesktopToolGate.FailsafeDisabled, refuse.Content);

            Assert.True(state.Reset());
            gate.SetAllowComputerControl(true);
            Assert.True(gate.AllowComputerControl);
            Assert.Equal(DesktopToolGate.ControlRequiresAuthorization,
                DesktopToolGate.RefuseControl(new ComputerControlGate(true, false)).Content);
        }
        finally
        {
            try { File.Delete(path); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void TryParseChord_DefaultsAndRejectsModifierOnly()
    {
        Assert.True(FailsafeChordDetector.TryParseChord(null, out var mods, out var vk, out var err));
        Assert.Null(err);
        Assert.Equal(FailsafeChordDetector.ModifierMask.Ctrl | FailsafeChordDetector.ModifierMask.Alt, mods);
        Assert.Equal(FailsafeChordDetector.VkPause, vk);

        Assert.False(FailsafeChordDetector.TryParseChord("Ctrl+Alt", out _, out _, out err));
        Assert.NotNull(err);
    }
}
