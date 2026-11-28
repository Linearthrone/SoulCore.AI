using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SoulCore.Adapters.Ws;
using SoulCore.Config;

namespace SoulCore.Host.Loop;

/// <summary>
/// Keeps looking for the Unreal socket. Startup tries once; this tries again
/// on <see cref="UnrealBridgeOptions.RecheckSeconds"/> while the bridge is down.
/// </summary>
public sealed class UnrealBridgeRecheckService : BackgroundService
{
    private readonly IUnrealVerbClient _unreal;
    private readonly UnrealBridgeOptions _options;
    private readonly ILogger<UnrealBridgeRecheckService> _logger;

    public UnrealBridgeRecheckService(
        IUnrealVerbClient unreal,
        IOptions<UnrealBridgeOptions> options,
        ILogger<UnrealBridgeRecheckService> logger)
    {
        _unreal = unreal ?? throw new ArgumentNullException(nameof(unreal));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = _options.RecheckSeconds;
        if (!_options.Enabled || seconds <= 0)
            return;

        _logger.LogInformation(
            "Unreal recheck every {Seconds}s until {Url} answers",
            seconds,
            _unreal.TargetUrl);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            if (_unreal.IsConnected)
                continue;

            try
            {
                await _unreal.EnsureConnectedAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Unreal recheck failed");
            }
        }
    }
}
