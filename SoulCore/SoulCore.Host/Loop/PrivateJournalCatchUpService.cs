using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SoulCore.Host.Loop;

/// <summary>
/// Once after Host start, give Victoria the recent talks that never became a note.
/// </summary>
public sealed class PrivateJournalCatchUpService : BackgroundService
{
    private readonly PrivateJournalKeeper _keeper;
    private readonly ILogger<PrivateJournalCatchUpService> _logger;

    public PrivateJournalCatchUpService(
        PrivateJournalKeeper keeper,
        ILogger<PrivateJournalCatchUpService> logger)
    {
        _keeper = keeper ?? throw new ArgumentNullException(nameof(keeper));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(25), stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            await _keeper.CatchUpAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Private journal catch-up failed");
        }
    }
}
