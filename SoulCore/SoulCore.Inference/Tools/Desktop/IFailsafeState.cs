namespace SoulCore.Inference.Tools.Desktop;

/// <summary>
/// Sticky desktop-control kill switch. Tripped by the House.Failsafe watchdog
/// (or operator). Remains off until an authenticated human reset — never by the model.
/// </summary>
public interface IFailsafeState
{
    bool IsTripped { get; }
    string? Reason { get; }
    DateTimeOffset? TrippedAtUtc { get; }

    /// <summary>Idempotent. Returns true only on the first transition to tripped.</summary>
    bool Trip(string reason);

    /// <summary>Idempotent human re-enable. Returns true only when clearing a trip.</summary>
    bool Reset();

    /// <summary>
    /// One-shot notice for Victoria's next turn preamble. Null when nothing pending.
    /// </summary>
    string? ConsumePromptNotice();
}
