namespace SoulCore.Inference.Tools.Desktop;

/// <summary>
/// Session-scoped tool access gates (seeded from <c>Tools</c> config).
/// Mutable at runtime via Settings UI / <c>POST /settings/tools</c> without rewriting appsettings.
/// </summary>
public interface IToolsAccessSettings
{
    bool AllowDesktopCapture { get; }
    bool AllowBrowserCapture { get; }
    bool AllowComputerControl { get; }

    /// <summary>Sticky failsafe kill switch — control stays off until human reset.</summary>
    bool IsFailsafeTripped { get; }
    bool AllowMt4Read { get; }
    bool AllowMt4Trade { get; }
    bool AllowEmailRead { get; }
    bool AllowEmailSend { get; }
    bool AllowEmailDelete { get; }

    /// <summary>When true, guest_shell may run sudo/su and apt/snap/flatpak (pipe-to-bash still refused).</summary>
    bool AllowGuestSudo { get; }

    /// <summary>Restore user cursor after Victoria's native click (soft cursor mode).</summary>
    bool SoftCursorRestore { get; }

    /// <summary>Read-only backend label from config (<c>llmod</c> / <c>native</c> / <c>hermes</c>).</summary>
    string DesktopBackend { get; }

    string BrowserBackend { get; }
    string Mt4Backend { get; }

    /// <summary>
    /// When non-empty, desktop tools are hard-scoped to matching window titles
    /// (see <c>Tools:DesktopTargetWindowTitle</c>).
    /// </summary>
    string DesktopTargetWindowTitle { get; }

    /// <summary>Presence Her screen SetParent of VirtualBox KsDevice (session).</summary>
    bool VmEmbedPane { get; }

    void SetAllowDesktopCapture(bool enabled);
    void SetAllowBrowserCapture(bool enabled);
    void SetAllowComputerControl(bool enabled);
    void SetAllowMt4Read(bool enabled);
    void SetAllowMt4Trade(bool enabled);
    void SetAllowEmailRead(bool enabled);
    void SetAllowEmailSend(bool enabled);
    void SetAllowEmailDelete(bool enabled);
    void SetAllowGuestSudo(bool enabled);
    void SetSoftCursorRestore(bool enabled);
    void SetVmEmbedPane(bool enabled);
}
