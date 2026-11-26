using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SoulCore.Inference.Presence;
using SoulCore.Memory;

namespace SoulCore.Host.Loop;

/// <summary>
/// PROP-17.1: while a runningId points at an in_progress (or due parked probe) row,
/// keep taking the next step after the chat turn has returned.
/// Never schedules suspended. Parked rows are only probed after park_until.
/// PROP-17.3: does not tick while the leisure inference lease is held.
/// PROP-18.8: parked probe pickup respects idle B3 soft budget (advances / tool time).
/// </summary>
public sealed class AssignedWorkHostedService : BackgroundService
{
    private readonly IAssignedWorkStore _store;
    private readonly IVictoriaTaskStore _tasks;
    private readonly AssignedWorkRunner _runner;
    private readonly WorkTurnGate _gate;
    private readonly IInferenceLease _lease;
    private readonly IIdleParkedWorkBudget _budget;
    private readonly ILogger<AssignedWorkHostedService> _logger;

    public AssignedWorkHostedService(
        IAssignedWorkStore store,
        IVictoriaTaskStore tasks,
        AssignedWorkRunner runner,
        WorkTurnGate gate,
        IInferenceLease lease,
        IIdleParkedWorkBudget budget,
        ILogger<AssignedWorkHostedService> logger)
    {
        _store = store;
        _tasks = tasks;
        _runner = runner;
        _gate = gate;
        _lease = lease;
        _budget = budget;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(8), stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            await _store.MigrateLegacyAsync(_tasks, stoppingToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Assigned-work legacy migration failed");
        }

        if (_store.RunningId is { } openId)
            _logger.LogInformation("Open assignment will keep running: id={Id}", openId);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await EnsureProbeCandidateAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Parked probe scan failed");
            }

            if (_store.RunningId is null)
            {
                await DelayAsync(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(false);
                continue;
            }

            if (_lease.IsHeld
                && string.Equals(_lease.Holder, InferenceLease.LeisureHolder, StringComparison.Ordinal))
            {
                await DelayAsync(TimeSpan.FromSeconds(3), stoppingToken).ConfigureAwait(false);
                continue;
            }

            var delay = TimeSpan.FromSeconds(8);
            try
            {
                await _gate.WaitAsync(stoppingToken).ConfigureAwait(false);
                try
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                        stoppingToken, _gate.WorkToken);
                    if (_lease.IsHeld
                        && string.Equals(_lease.Holder, InferenceLease.LeisureHolder, StringComparison.Ordinal))
                    {
                        delay = TimeSpan.FromSeconds(3);
                    }
                    else if (_store.RunningId is not null)
                        delay = await _runner.RunOnePassAsync(linked.Token).ConfigureAwait(false);
                }
                finally
                {
                    _gate.Release();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("Assigned work pass interrupted — Kayleigh said stop");
                delay = TimeSpan.FromSeconds(2);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Assigned work pass failed; the pointer stays");
                delay = TimeSpan.FromSeconds(20);
            }

            await DelayAsync(delay, stoppingToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// When idle, find one parked row whose park_until has elapsed and set it as running for a single probe.
    /// PROP-18.8: skips entirely when B3 budget is exhausted or a serial advance is already open.
    /// </summary>
    private async Task EnsureProbeCandidateAsync(CancellationToken cancellationToken)
    {
        if (_store.RunningId is not null)
            return;

        // PROP-18.19 / F2: probe pickup is parked-work (not exempt) — gate through IsExemptKind.
        if (FileIdleParkedWorkBudget.IsExemptKind("parked-work"))
        {
            throw new InvalidOperationException(
                "B3 catalog drift: parked-work must not be IsExemptKind — probes consume idle parked budget.");
        }

        if (!_budget.CanStartAdvance())
        {
            var snap = _budget.GetSnapshot();
            if (snap.Exhausted)
            {
                _logger.LogDebug(
                    "Parked probe scan skipped — B3 budget exhausted ({Reason}) day={Day} advances={Used}/{Cap} toolMin={Tool:F1}/{ToolCap}",
                    snap.ExhaustReason,
                    snap.LocalDay,
                    snap.AdvancesUsed,
                    snap.AdvancesCap,
                    snap.ToolMinutesUsed,
                    snap.ToolMinutesCap);
            }
            return;
        }

        var parked = await _tasks.ListAsync("parked", cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        foreach (var row in parked)
        {
            if (!LeisureEligibility.IsParkProbeDue(row, now))
                continue;
            _store.SetRunning(row.Id);
            _logger.LogInformation("Parked task due for probe: id={Id}", row.Id);
            return;
        }
    }

    private static async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Host is stopping.
        }
    }
}
