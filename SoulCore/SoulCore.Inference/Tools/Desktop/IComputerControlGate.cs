namespace SoulCore.Inference.Tools.Desktop;

/// <summary>
/// Session gate for desktop (and later browser) control tools (BED-135).
/// Capture and computer control default on (TASK-177); still toggleable per
/// session via <see cref="SetAllowComputerControl"/>.
/// </summary>
public interface IComputerControlGate
{
    /// <summary>Read-only capture / window list/focus allowed.</summary>
    bool AllowDesktopCapture { get; }

    /// <summary>
    /// Write/control (click/type/key) allowed for this session and not blocked by failsafe.
    /// </summary>
    bool AllowComputerControl { get; }

    /// <summary>Sticky failsafe kill switch is active (survives Host restart until reset).</summary>
    bool IsFailsafeTripped { get; }

    /// <summary>
    /// Per-session toggle. Does not persist across Host restarts.
    /// Callers (settings UI / chat command) set this after user consent.
    /// Ignored while failsafe is tripped (model cannot re-enable control).
    /// </summary>
    void SetAllowComputerControl(bool enabled);
}
