namespace SoulCore.Config;

/// <summary>
/// Desktop-control kill switch (panic chord + corner kill). Host seeds a sticky
/// tripped flag; the House.Failsafe watchdog process owns the low-level hooks.
/// </summary>
public sealed class FailsafeOptions
{
    public const string SectionName = "Failsafe";

    /// <summary>When false, Host does not start the watchdog and trip endpoints are no-ops for detectors.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Default panic chord. Example: <c>Ctrl+Alt+Pause</c>.</summary>
    public string Hotkey { get; set; } = "Ctrl+Alt+Pause";

    /// <summary>Hold physical cursor in any virtual-screen corner to trip.</summary>
    public bool CornerKillEnabled { get; set; } = true;

    /// <summary>How long the cursor must stay in a corner before trip (ms).</summary>
    public int CornerDwellMs { get; set; } = 600;
}
