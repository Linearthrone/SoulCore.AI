using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SoulCore.Adapters.Ws;
using SoulCore.Config;
using SoulCore.Host.Loop;
using SoulCore.Host.Ws;
using SoulCore.Inference.Presence;
using SoulCore.Inference.Tools.Browser;
using SoulCore.Inference.Tools.Desktop;
using SoulCore.Protocol;
using IInferenceLease = SoulCore.Inference.Presence.IInferenceLease;
using ILeisureSession = SoulCore.Inference.Presence.ILeisureSession;

namespace SoulCore.Host.Failsafe;

/// <summary>
/// Idempotent trip/reset for desktop-control failsafe. Fast path even mid-tool.
/// </summary>
public sealed class FailsafeTripCoordinator
{
    private readonly IFailsafeState _state;
    private readonly IToolsAccessSettings _access;
    private readonly WorkTurnGate _turnGate;
    private readonly IInferenceLease? _lease;
    private readonly ILeisureSession? _leisure;
    private readonly VoiceCallHandler? _voice;
    private readonly IBrowserBridge? _browser;
    private readonly IDesktopViewHub? _desktopView;
    private readonly IVictoriaBrowserViewHub? _browserView;
    private readonly PresenceWsHub _hub;
    private readonly IPresenceActivityHub? _activity;
    private readonly IOptions<FailsafeOptions> _options;
    private readonly ILogger<FailsafeTripCoordinator> _logger;

    public FailsafeTripCoordinator(
        IFailsafeState state,
        IToolsAccessSettings access,
        WorkTurnGate turnGate,
        PresenceWsHub hub,
        IOptions<FailsafeOptions> options,
        ILogger<FailsafeTripCoordinator> logger,
        IInferenceLease? lease = null,
        ILeisureSession? leisure = null,
        VoiceCallHandler? voice = null,
        IBrowserBridge? browser = null,
        IDesktopViewHub? desktopView = null,
        IVictoriaBrowserViewHub? browserView = null,
        IPresenceActivityHub? activity = null)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _turnGate = turnGate ?? throw new ArgumentNullException(nameof(turnGate));
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _lease = lease;
        _leisure = leisure;
        _voice = voice;
        _browser = browser;
        _desktopView = desktopView;
        _browserView = browserView;
        _activity = activity;
    }

    public object StatusDto()
    {
        var opts = _options.Value ?? new FailsafeOptions();
        return new
        {
            enabled = opts.Enabled,
            tripped = _state.IsTripped,
            reason = _state.Reason,
            trippedAtUtc = _state.TrippedAtUtc,
            hotkey = string.IsNullOrWhiteSpace(opts.Hotkey) ? "Ctrl+Alt+Pause" : opts.Hotkey.Trim(),
            cornerKillEnabled = opts.CornerKillEnabled,
            cornerDwellMs = opts.CornerDwellMs,
            allowComputerControl = _access.AllowComputerControl,
        };
    }

    public async Task<object> TripAsync(string? reason, CancellationToken ct = default)
    {
        var cleaned = string.IsNullOrWhiteSpace(reason) ? "failsafe" : reason.Trim();
        var first = _state.Trip(cleaned);
        // Always force session control off; model cannot flip it back while sticky.
        _access.SetAllowComputerControl(false);

        if (first)
        {
            _logger.LogWarning("Failsafe tripped ({Reason}) at {At:u}", cleaned, _state.TrippedAtUtc);
            _activity?.NoteTool($"failsafe tripped: {cleaned}");

            try { _lease?.Abort("failsafe"); } catch { /* ignore */ }
            try { _leisure?.Clear(); } catch { /* ignore */ }
            try { _turnGate.Interrupt(); } catch { /* ignore */ }
            try { _voice?.CancelAllSpeak(); } catch { /* ignore */ }
            try { _browser?.AbortInFlight(); } catch { /* ignore */ }
            try { FailsafeInputRelease.ReleaseAll(); } catch { /* ignore */ }
            try { _desktopView?.ClearCursor($"failsafe tripped: {cleaned}"); } catch { /* ignore */ }
            try { _browserView?.ClearCursor($"failsafe tripped: {cleaned}"); } catch { /* ignore */ }

            await BroadcastAsync(tripped: true, cleaned, ct).ConfigureAwait(false);
        }

        return StatusDto();
    }

    public async Task<object> ResetAsync(CancellationToken ct = default)
    {
        var cleared = _state.Reset();
        if (cleared)
        {
            _logger.LogInformation("Failsafe reset by operator at {At:u}", DateTimeOffset.UtcNow);
            _activity?.NoteTool("failsafe reset");
            // Re-enable session control for the operator; she still owns Tools & Access.
            _access.SetAllowComputerControl(true);
            await BroadcastAsync(tripped: false, reason: null, ct).ConfigureAwait(false);
        }

        return StatusDto();
    }

    private async Task BroadcastAsync(bool tripped, string? reason, CancellationToken ct)
    {
        try
        {
            var frame = SoulCoreFrame.Create(
                SoulCoreFrameTypes.FailsafeEvent,
                new
                {
                    tripped,
                    reason,
                    atUtc = DateTimeOffset.UtcNow,
                    hotkey = (_options.Value ?? new FailsafeOptions()).Hotkey,
                });
            await _hub.SendAsync(frame.ToJson(), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failsafe Presence broadcast failed");
        }
    }
}
