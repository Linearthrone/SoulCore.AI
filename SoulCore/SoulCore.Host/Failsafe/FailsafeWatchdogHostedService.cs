using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SoulCore.Config;
using SoulCore.Host.Ws;

namespace SoulCore.Host.Failsafe;

/// <summary>
/// Starts and restarts the House.Failsafe watchdog process (own hooks + message pump).
/// No-op when Failsafe:Enabled is false or the exe is missing (Linux CI).
/// </summary>
public sealed class FailsafeWatchdogHostedService : BackgroundService
{
    private readonly IOptions<FailsafeOptions> _options;
    private readonly IOptions<HostBindOptions> _bind;
    private readonly IConfiguration _config;
    private readonly ILogger<FailsafeWatchdogHostedService> _logger;
    private Process? _process;

    public FailsafeWatchdogHostedService(
        IOptions<FailsafeOptions> options,
        IOptions<HostBindOptions> bind,
        IConfiguration config,
        ILogger<FailsafeWatchdogHostedService> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _bind = bind ?? throw new ArgumentNullException(nameof(bind));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opts = _options.Value ?? new FailsafeOptions();
        if (!opts.Enabled)
        {
            _logger.LogInformation("Failsafe watchdog disabled (Failsafe:Enabled=false)");
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            _logger.LogInformation("Failsafe watchdog skipped — Windows-only hooks");
            return;
        }

        var exe = ResolveExePath();
        if (exe is null)
        {
            _logger.LogWarning(
                "House.Failsafe.exe not found next to Host — desktop failsafe hooks will not run");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(exe, opts, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failsafe watchdog crashed; restarting in 2s");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        KillProcess();
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RunOnceAsync(string exe, FailsafeOptions opts, CancellationToken ct)
    {
        var bind = _bind.Value ?? new HostBindOptions();
        var baseUrl = $"http://{bind.BindAddress}:{bind.Port}";
        var token = CompanionWsAuth.ResolveConfiguredToken(_config) ?? "";

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory,
        };
        psi.ArgumentList.Add("--host");
        psi.ArgumentList.Add(baseUrl);
        psi.ArgumentList.Add("--hotkey");
        psi.ArgumentList.Add(string.IsNullOrWhiteSpace(opts.Hotkey) ? "Ctrl+Alt+Pause" : opts.Hotkey.Trim());
        psi.ArgumentList.Add("--corner-dwell-ms");
        psi.ArgumentList.Add(Math.Max(50, opts.CornerDwellMs).ToString());
        psi.ArgumentList.Add("--corner-enabled");
        psi.ArgumentList.Add(opts.CornerKillEnabled ? "true" : "false");
        if (!string.IsNullOrWhiteSpace(token))
        {
            psi.ArgumentList.Add("--token");
            psi.ArgumentList.Add(token);
        }

        _logger.LogInformation("Starting failsafe watchdog: {Exe}", exe);
        _process = Process.Start(psi);
        if (_process is null)
            throw new InvalidOperationException("Failed to start House.Failsafe");

        try
        {
            await _process.WaitForExitAsync(ct).ConfigureAwait(false);
            _logger.LogWarning(
                "Failsafe watchdog exited with code {Code}",
                _process.ExitCode);
        }
        finally
        {
            KillProcess();
        }
    }

    private void KillProcess()
    {
        var p = _process;
        _process = null;
        if (p is null)
            return;
        try
        {
            if (!p.HasExited)
                p.Kill(entireProcessTree: true);
        }
        catch
        {
            // ignore
        }

        try { p.Dispose(); }
        catch { /* ignore */ }
    }

    internal static string? ResolveExePath()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "House.Failsafe.exe"),
            Path.Combine(baseDir, "House.Failsafe", "House.Failsafe.exe"),
            Path.Combine(baseDir, "..", "House.Failsafe", "House.Failsafe.exe"),
            Path.Combine(baseDir, "..", "..", "..", "..", "House", "House.Failsafe", "bin", "Debug", "net8.0", "House.Failsafe.exe"),
            Path.Combine(baseDir, "..", "..", "..", "..", "House", "House.Failsafe", "bin", "Release", "net8.0", "House.Failsafe.exe"),
            Path.Combine(baseDir, "..", "..", "..", "..", "House", "House.Failsafe", "bin", "Debug", "net8.0-windows", "House.Failsafe.exe"),
            Path.Combine(baseDir, "..", "..", "..", "..", "House", "House.Failsafe", "bin", "Release", "net8.0-windows", "House.Failsafe.exe"),
        };

        foreach (var c in candidates)
        {
            try
            {
                var full = Path.GetFullPath(c);
                if (File.Exists(full))
                    return full;
            }
            catch
            {
                // ignore bad paths
            }
        }

        return null;
    }
}
