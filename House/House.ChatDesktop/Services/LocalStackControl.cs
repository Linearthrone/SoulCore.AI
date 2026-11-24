using System.Diagnostics;
using System.Net.Http;

namespace House.ChatDesktop.Services;

/// <summary>
/// Loopback-only local stack control: Host scripts + Ollama / Comfy probes.
/// Never targets non-127.0.0.1.
/// </summary>
public sealed class LocalStackControl : IDisposable
{
    public const string OllamaTagsUrl = "http://127.0.0.1:11434/api/tags";
    public const string ComfyUiUrl = "http://127.0.0.1:8188/system_stats";

    /// <summary>Env override for repo root when Presence is installed outside the checkout.</summary>
    public const string RepoRootEnvName = "HOUSE_SOULCORE_REPO";

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(4) };
    private string? _repoRoot;

    public LocalStackControl(string? configuredRepoRoot = null)
    {
        _repoRoot = ResolveRepoRoot(configuredRepoRoot);
    }

    public string? RepoRoot => _repoRoot;

    /// <summary>
    /// Update persisted/config root and re-resolve (e.g. after Settings save).
    /// </summary>
    public void SetConfiguredRepoRoot(string? configuredRepoRoot) =>
        _repoRoot = ResolveRepoRoot(configuredRepoRoot);

    public async Task<bool> ProbeUrlAsync(string url, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public Task<bool> ProbeOllamaAsync(CancellationToken ct = default) =>
        ProbeUrlAsync(OllamaTagsUrl, ct);

    public Task<bool> ProbeComfyAsync(CancellationToken ct = default) =>
        ProbeUrlAsync(ComfyUiUrl, ct);

    public Task<bool> ProbeHostHealthAsync(CancellationToken ct = default)
    {
        var url = $"http://{ConnectionDefaults.Host}:{ConnectionDefaults.Port}/health";
        return ProbeUrlAsync(url, ct);
    }

    /// <summary>Guest VM name for operator Start / Save / Power off.</summary>
    public const string SandboxVmName = "KsDevice";

    /// <summary>Is KsDevice running? Loopback/local VBoxManage only.</summary>
    public async Task<bool> ProbeSandboxAsync(CancellationToken ct = default)
    {
        try
        {
            var vbox = FindVBoxManage();
            if (vbox is null)
                return false;

            using var proc = Process.Start(CreateVBoxPsi(vbox, new[] { "list", "runningvms" }));
            if (proc is null) return false;
            var stdout = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            return stdout.Contains(SandboxVmName, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Operator Start VM — never auto-called on Presence open.</summary>
    public Task<LocalStackActionResult> StartSandboxVmAsync(CancellationToken ct = default) =>
        RunVBoxManageAsync(new[] { "startvm", SandboxVmName, "--type", "gui" }, ct);

    /// <summary>Save state (hibernate-style) for KsDevice.</summary>
    public Task<LocalStackActionResult> SaveSandboxVmAsync(CancellationToken ct = default) =>
        RunVBoxManageAsync(new[] { "controlvm", SandboxVmName, "savestate" }, ct);

    /// <summary>Power off KsDevice (caller confirms).</summary>
    public Task<LocalStackActionResult> PowerOffSandboxVmAsync(CancellationToken ct = default) =>
        RunVBoxManageAsync(new[] { "controlvm", SandboxVmName, "poweroff" }, ct);

    /// <summary>
    /// Soft recover: save state then start GUI (window gone but session still healthy).
    /// </summary>
    public async Task<LocalStackActionResult> RecoverSandboxVmGuiAsync(CancellationToken ct = default)
    {
        var save = await SaveSandboxVmAsync(ct).ConfigureAwait(false);
        if (!save.Ok)
        {
            // Save often fails when the session is already wedged — escalate.
            var hard = await ForceUnlockSandboxVmAsync(ct).ConfigureAwait(false);
            return hard.Ok
                ? LocalStackActionResult.Succeed("Recover UI escalated to force-unlock: " + hard.Detail)
                : LocalStackActionResult.Fail(
                    "Recover UI: save state failed (" + save.Detail + "); force-unlock also failed: "
                    + hard.Detail);
        }

        await Task.Delay(900, ct).ConfigureAwait(false);

        var start = await StartSandboxVmAsync(ct).ConfigureAwait(false);
        if (start.Ok)
        {
            return LocalStackActionResult.Succeed(
                "Recovered GUI (save state -> start) - Her screen should re-embed shortly");
        }

        var unlocked = await ForceUnlockSandboxVmAsync(ct).ConfigureAwait(false);
        return unlocked.Ok
            ? LocalStackActionResult.Succeed(
                "Recover UI: start failed (" + start.Detail + "); force-unlock OK: " + unlocked.Detail)
            : LocalStackActionResult.Fail(
                "Recover UI: start failed (" + start.Detail + "); force-unlock failed: "
                + unlocked.Detail);
    }

    /// <summary>Relative path for stuck-session recovery (tests + ForceUnlockSandboxVmAsync).</summary>
    public const string ForceUnlockSandboxRelativeScript =
        "House\\scripts\\force-unlock-victoria-sandbox.ps1";

    /// <summary>
    /// Hard recover for stuck saved/locked sessions: run
    /// <c>House/scripts/force-unlock-victoria-sandbox.ps1</c> (kills Host COM holders,
    /// emergencystop/poweroff, discardstate if needed, start GUI).
    /// </summary>
    public Task<LocalStackActionResult> ForceUnlockSandboxVmAsync(CancellationToken ct = default) =>
        RunScriptAsync(ForceUnlockSandboxRelativeScript, Array.Empty<string>(), ct, wait: true);

    private static ProcessStartInfo CreateVBoxPsi(string vbox, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = vbox,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        return psi;
    }

    private async Task<LocalStackActionResult> RunVBoxManageAsync(
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        var vbox = FindVBoxManage();
        if (vbox is null)
        {
            return new LocalStackActionResult(
                false,
                "VBoxManage not found — install VirtualBox or put VBoxManage on PATH.");
        }

        try
        {
            using var proc = Process.Start(CreateVBoxPsi(vbox, args));
            if (proc is null)
                return new LocalStackActionResult(false, "Failed to start VBoxManage");

            var stdout = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            var stderr = await proc.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            var detail = string.Join(" ", new[] { stdout, stderr }
                .Select(s => s.Trim())
                .Where(s => s.Length > 0));
            if (detail.Length > 240)
                detail = detail[..240] + "…";
            if (proc.ExitCode == 0)
                return new LocalStackActionResult(true, string.IsNullOrWhiteSpace(detail) ? "ok" : detail);
            return new LocalStackActionResult(false,
                string.IsNullOrWhiteSpace(detail) ? $"VBoxManage exit {proc.ExitCode}" : detail);
        }
        catch (Exception ex)
        {
            return new LocalStackActionResult(false, ex.Message);
        }
    }

    private static string? FindVBoxManage()
    {
        var candidates = new[]
        {
            @"C:\Program Files\Oracle\VirtualBox\VBoxManage.exe",
            @"C:\Program Files\Oracle\VirtualBox\VBoxManage",
            "/usr/bin/VBoxManage",
            "VBoxManage"
        };
        foreach (var c in candidates)
        {
            if (c is "VBoxManage")
                return c;
            if (File.Exists(c))
                return c;
        }

        return null;
    }

    public Task<LocalStackActionResult> StartHostAsync(CancellationToken ct = default) =>
        RunScriptAsync("SoulCore\\scripts\\start-soulcore.ps1", Array.Empty<string>(), ct);

    public Task<LocalStackActionResult> StopHostAsync(CancellationToken ct = default) =>
        RunScriptAsync("SoulCore\\scripts\\stop-soulcore.ps1", Array.Empty<string>(), ct);

    public Task<LocalStackActionResult> RestartHostAsync(CancellationToken ct = default) =>
        // Must rebuild: stop→start alone reused a stale DLL and left /health version stuck.
        RunScriptAsync(
            "SoulCore\\scripts\\start-soulcore.ps1",
            new[] { "-ForceRebuild", "-RestartHost" },
            ct,
            wait: true);

    public Task<LocalStackActionResult> StartAllAsync(CancellationToken ct = default) =>
        RunScriptAsync("ALLSTART.ps1", Array.Empty<string>(), ct);

    public Task<LocalStackActionResult> StartOllamaAsync(CancellationToken ct = default) =>
        RunPowerShellInlineAsync(
            @"
$ErrorActionPreference='Stop'
try {
  $r = Invoke-WebRequest -Uri 'http://127.0.0.1:11434/api/tags' -UseBasicParsing -TimeoutSec 2
  if ($r.StatusCode -eq 200) { 'Ollama already up'; exit 0 }
} catch {}
$ollama = Get-Command ollama -ErrorAction SilentlyContinue
if (-not $ollama) { throw 'ollama not on PATH' }
Start-Process -FilePath $ollama.Source -ArgumentList @('serve') -WindowStyle Hidden
Start-Sleep -Seconds 2
$r2 = Invoke-WebRequest -Uri 'http://127.0.0.1:11434/api/tags' -UseBasicParsing -TimeoutSec 5
'Ollama serve started'
",
            ct);

    public Task<LocalStackActionResult> RestartChatDesktopAsync(CancellationToken ct = default) =>
        RunScriptAsync("start-desktopgui.ps1", Array.Empty<string>(), ct, wait: false);

    /// <summary>PROP-16.2 relative path from repo root (Presence spawns detached).</summary>
    public const string RestartStackRelativeScript = "House\\scripts\\restart-stack.ps1";

    /// <summary>Repo-root full stop. Tray "Full Shutdown" spawns this detached.</summary>
    public const string AllStopRelativeScript = "ALLSTOP.ps1";

    /// <summary>Bumps SoulCore.Host csproj Version so /health version moves after Update.</summary>
    public const string BumpVersionsRelativeScript = "House\\scripts\\bump-versions.ps1";

    /// <summary>
    /// PROP-16: git fetch + ahead/behind vs upstream + dirty porcelain.
    /// </summary>
    public async Task<LocalStackGitStatus> GetGitStatusAsync(CancellationToken ct = default)
    {
        if (RepoRoot is null)
        {
            return LocalStackGitStatus.Unavailable(
                "SoulCore repo not found. Set HOUSE_SOULCORE_REPO or Presence Settings → SoulCore repo folder.");
        }

        var fetch = await RunGitAsync(new[] { "fetch", "--quiet" }, ct).ConfigureAwait(false);
        if (!fetch.Ok)
        {
            return LocalStackGitStatus.Unavailable($"git fetch failed: {fetch.Detail}");
        }

        var upstream = await RunGitAsync(
            new[] { "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}" },
            ct).ConfigureAwait(false);
        var upstreamName = upstream.Ok ? upstream.Detail.Trim() : null;

        var behind = 0;
        var ahead = 0;
        if (upstream.Ok)
        {
            var counts = await RunGitAsync(
                new[] { "rev-list", "--left-right", "--count", "@{u}...HEAD" },
                ct).ConfigureAwait(false);
            if (!counts.Ok)
                return LocalStackGitStatus.Unavailable($"git rev-list failed: {counts.Detail}");
            _ = TryParseRevListLeftRight(counts.Detail, out behind, out ahead);
        }

        var porcelain = await RunGitAsync(new[] { "status", "--porcelain" }, ct).ConfigureAwait(false);
        if (!porcelain.Ok)
            return LocalStackGitStatus.Unavailable($"git status failed: {porcelain.Detail}");

        var dirty = IsPorcelainDirty(porcelain.Detail);
        var detail = BuildGitStatusDetail(behind, ahead, dirty, upstreamName);
        return new LocalStackGitStatus(true, behind, ahead, dirty, upstreamName, detail);
    }

    /// <summary>PROP-16: fast-forward only pull. Never force / hard-reset.</summary>
    public async Task<LocalStackActionResult> PullAsync(CancellationToken ct = default)
    {
        if (RepoRoot is null)
            return LocalStackActionResult.Fail(
                "repo root not found — set HOUSE_SOULCORE_REPO or Settings → SoulCore repo folder");

        var pull = await RunGitAsync(new[] { "pull", "--ff-only" }, ct).ConfigureAwait(false);
        if (!pull.Ok)
        {
            return LocalStackActionResult.Fail(
                $"git pull --ff-only failed (no force, no hard reset): {pull.Detail}");
        }

        return LocalStackActionResult.Succeed(
            string.IsNullOrWhiteSpace(pull.Detail) ? "git pull --ff-only ok" : pull.Detail);
    }

    /// <summary>
    /// PROP-16: bump Host patch version, rebuild + restart via start-soulcore.ps1, poll /health.
    /// Rebuild alone does not change /health version — the csproj stamp must move.
    /// Fails if /health version is unchanged after bump+rebuild (stale Host reuse).
    /// </summary>
    public async Task<LocalStackActionResult> UpdateHostAsync(
        CancellationToken ct = default,
        int hostReadyTimeoutSec = 120,
        IProgress<string>? progress = null)
    {
        if (RepoRoot is null)
            return LocalStackActionResult.Fail(
                "repo root not found — set HOUSE_SOULCORE_REPO or Settings → SoulCore repo folder");

        var versionBefore = await TryReadHostVersionAsync(ct).ConfigureAwait(false);

        progress?.Report("Bumping Host version…");
        var bump = await RunScriptAsync(
            BumpVersionsRelativeScript,
            new[] { "-Target", "host", "-Part", "patch" },
            ct,
            wait: true).ConfigureAwait(false);
        if (!bump.Ok)
            return LocalStackActionResult.Fail($"Host version bump failed: {bump.Detail}");

        progress?.Report("Rebuilding and restarting Host…");
        var rebuild = await RunScriptAsync(
            "SoulCore\\scripts\\start-soulcore.ps1",
            new[] { "-ForceRebuild", "-RestartHost" },
            ct,
            wait: true).ConfigureAwait(false);
        if (!rebuild.Ok)
            return LocalStackActionResult.Fail($"Host rebuild failed: {rebuild.Detail}");

        var timeout = Math.Clamp(hostReadyTimeoutSec, 15, 300);
        var deadline = DateTime.UtcNow.AddSeconds(timeout);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (await ProbeHostHealthAsync(ct).ConfigureAwait(false))
            {
                var hostVer = await TryReadHostVersionAsync(ct).ConfigureAwait(false);
                if (!HostVersionMoved(versionBefore, hostVer))
                {
                    return LocalStackActionResult.Fail(
                        $"Host /health still reports '{hostVer ?? "(missing)"}' after bump+rebuild " +
                        $"(was '{versionBefore ?? "(missing)"}'). Stale process was likely reused — " +
                        $"check SoulCore/scripts/.soulcore-host.log and free port {ConnectionDefaults.Port}, then Update again. " +
                        $"Bump: {bump.Detail}");
                }

                progress?.Report(string.IsNullOrWhiteSpace(hostVer)
                    ? "Host healthy"
                    : $"Host healthy ({hostVer})");
                var detail = string.IsNullOrWhiteSpace(hostVer)
                    ? (string.IsNullOrWhiteSpace(rebuild.Detail) ? "Host rebuilt and healthy" : rebuild.Detail)
                    : $"Host {hostVer} - {bump.Detail}";
                return LocalStackActionResult.Succeed(detail);
            }

            progress?.Report("Waiting for Host /health…");
            await Task.Delay(1000, ct).ConfigureAwait(false);
        }

        return LocalStackActionResult.Fail(
            $"Host rebuild ran but /health did not answer within {timeout}s. Detail: {rebuild.Detail}");
    }

    /// <summary>
    /// True when post-update /health version differs from the pre-update reading.
    /// Empty→empty is not a move (cannot verify).
    /// </summary>
    public static bool HostVersionMoved(string? before, string? after)
    {
        var a = (before ?? "").Trim();
        var b = (after ?? "").Trim();
        if (b.Length == 0)
            return false;
        if (a.Length == 0)
            return true; // first readable version after rebuild counts as progress
        return !string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string?> TryReadHostVersionAsync(CancellationToken ct)
    {
        try
        {
            var url = $"http://{ConnectionDefaults.Host}:{ConnectionDefaults.Port}/health";
            using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await System.Text.Json.JsonDocument.ParseAsync(stream, cancellationToken: ct)
                .ConfigureAwait(false);
            if (doc.RootElement.TryGetProperty("version", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String)
                return v.GetString();
            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// PROP-16: spawn restart-stack.ps1 detached (ALLSTOP kills Presence — must not await).
    /// </summary>
    public Task<LocalStackActionResult> RestartStackAsync(CancellationToken ct = default) =>
        RunScriptAsync(RestartStackRelativeScript, Array.Empty<string>(), ct, wait: false);

    /// <summary>
    /// Tray Full Shutdown: spawn ALLSTOP.ps1 detached. ALLSTOP kills Presence, so do not await.
    /// </summary>
    public Task<LocalStackActionResult> StopStackAsync(CancellationToken ct = default) =>
        RunScriptAsync(AllStopRelativeScript, Array.Empty<string>(), ct, wait: false);

    /// <summary>Parse <c>git rev-list --left-right --count A...B</c> stdout (<c>left right</c>).</summary>
    public static bool TryParseRevListLeftRight(string? stdout, out int left, out int right)
    {
        left = 0;
        right = 0;
        if (string.IsNullOrWhiteSpace(stdout))
            return false;
        var parts = stdout.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            return false;
        return int.TryParse(parts[0], out left) && int.TryParse(parts[1], out right);
    }

    public static bool IsPorcelainDirty(string? porcelainStdout) =>
        !string.IsNullOrWhiteSpace(porcelainStdout);

    public static string BuildGitStatusDetail(int behind, int ahead, bool dirty, string? upstream)
    {
        var bits = new List<string>();
        if (!string.IsNullOrWhiteSpace(upstream))
            bits.Add($"upstream {upstream}");
        if (behind == 0 && ahead == 0)
            bits.Add("up to date");
        else
        {
            if (behind > 0) bits.Add($"behind {behind}");
            if (ahead > 0) bits.Add($"ahead {ahead}");
        }

        bits.Add(dirty ? "working tree dirty" : "clean");
        return string.Join("; ", bits);
    }

    private async Task<LocalStackActionResult> RunGitAsync(IReadOnlyList<string> gitArgs, CancellationToken ct)
    {
        if (RepoRoot is null)
            return LocalStackActionResult.Fail("repo root not found");

        var args = new List<string> { "-C", RepoRoot };
        args.AddRange(gitArgs);
        return await RunProcessAsync("git", args, RepoRoot, ct, wait: true).ConfigureAwait(false);
    }

    /// <summary>
    /// Ensure chat can work: Ollama (if missing) + SoulCore.Host on loopback.
    /// Does not relaunch Presence / ALLSTART GUI (avoids duplicate windows).
    /// </summary>
    public async Task<LocalStackEnsureResult> EnsureStackForChatAsync(
        CancellationToken ct = default,
        int hostReadyTimeoutSec = 90,
        IProgress<string>? progress = null)
    {
        if (RepoRoot is null)
        {
            return LocalStackEnsureResult.Fail(
                "SoulCore repo not found. Set HOUSE_SOULCORE_REPO or Presence Settings → SoulCore repo folder " +
                "(the folder that contains ALLSTART.ps1), then reopen Presence.");
        }

        progress?.Report($"Repo: {RepoRoot}");

        var configuredPort = TryReadConfiguredHostPort(RepoRoot);
        if (configuredPort is int cfgPort && cfgPort != ConnectionDefaults.Port)
        {
            return LocalStackEnsureResult.Fail(
                $"SoulCore repo folder '{RepoRoot}' is configured for Host.Port={cfgPort}, " +
                $"but Presence connects to :{ConnectionDefaults.Port}. " +
                $"Set Settings → SoulCore repo folder to the .house_victoria\\SoulCore.AI checkout " +
                $"(or set HOUSE_SOULCORE_REPO). The old Soul_Core tree usually binds :7700.");
        }

        var ollamaWasUp = await ProbeOllamaAsync(ct).ConfigureAwait(false);
        if (!ollamaWasUp)
        {
            progress?.Report("Starting Ollama…");
            var ollama = await StartOllamaAsync(ct).ConfigureAwait(false);
            if (!ollama.Ok)
            {
                // Host can still start; chat will fail without a model — surface warning but continue.
                progress?.Report($"Ollama: {ollama.Detail}");
            }
            else
            {
                progress?.Report("Ollama up");
            }
        }
        else
        {
            progress?.Report("Ollama already up");
        }

        // A healthy Host on this checkout's port stays up. Running start-soulcore
        // on every Presence open used to reap that process and then time out.
        var hostWasUp = await ProbeHostHealthAsync(ct).ConfigureAwait(false);
        if (hostWasUp)
        {
            progress?.Report("Host already listening");
            return LocalStackEnsureResult.Succeed(
                hostStarted: false,
                ollamaStarted: !ollamaWasUp,
                detail: "Host already listening.");
        }

        progress?.Report("Starting SoulCore.Host...");
        var start = await StartHostAsync(ct).ConfigureAwait(false);
        if (!start.Ok)
        {
            return LocalStackEnsureResult.Fail($"Host start failed: {start.Detail}");
        }

        var deadline = DateTime.UtcNow.AddSeconds(Math.Clamp(hostReadyTimeoutSec, 15, 300));
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (await ProbeHostHealthAsync(ct).ConfigureAwait(false))
            {
                progress?.Report("Host healthy");
                return LocalStackEnsureResult.Succeed(
                    hostStarted: true,
                    ollamaStarted: !ollamaWasUp,
                    detail: start.Detail);
            }

            progress?.Report("Waiting for Host /health…");
            await Task.Delay(1000, ct).ConfigureAwait(false);
        }

        var mismatch = await DescribePortMismatchAsync(ct).ConfigureAwait(false);
        return LocalStackEnsureResult.Fail(
            $"Host start ran but /health on :{ConnectionDefaults.Port} did not answer within {hostReadyTimeoutSec}s. " +
            $"Detail: {start.Detail}.{mismatch}");
    }

    /// <summary>
    /// When Presence expects :7710 but the configured repo (or another Host) only answers
    /// on :7700, surface that — the classic "Soul_Core vs .house_victoria" footgun.
    /// </summary>
    private async Task<string> DescribePortMismatchAsync(CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var resp = await http.GetAsync("http://127.0.0.1:7700/health", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return string.Empty;

            var configuredPort = TryReadConfiguredHostPort(RepoRoot);
            var hint = configuredPort is int p && p != ConnectionDefaults.Port
                ? $" Settings → SoulCore repo folder is '{RepoRoot}' whose appsettings Host.Port={p}; Presence expects {ConnectionDefaults.Port}. Point the folder at the .house_victoria\\SoulCore.AI checkout (or set HOUSE_SOULCORE_REPO)."
                : $" A Host is listening on :7700 but Presence talks to :{ConnectionDefaults.Port}. Fix Settings → SoulCore repo folder (must be the checkout that binds {ConnectionDefaults.Port}).";
            return hint;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static int? TryReadConfiguredHostPort(string? repoRoot)
    {
        if (string.IsNullOrWhiteSpace(repoRoot))
            return null;
        try
        {
            var path = Path.Combine(repoRoot, "SoulCore", "SoulCore.Host", "appsettings.json");
            if (!File.Exists(path))
                path = Path.Combine(repoRoot, "SoulCore.Host", "appsettings.json");
            if (!File.Exists(path))
                return null;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("Host", out var host)
                && host.TryGetProperty("Port", out var portEl)
                && portEl.TryGetInt32(out var port)
                && port is > 0 and < 65536)
            {
                return port;
            }
        }
        catch
        {
            // Best-effort diagnosis only.
        }

        return null;
    }

    private Task<LocalStackActionResult> RunScriptAsync(
        string relativeScript,
        IReadOnlyList<string> extraArgs,
        CancellationToken ct,
        bool wait = true)
    {
        if (RepoRoot is null)
            return Task.FromResult(LocalStackActionResult.Fail(
                "repo root not found — set HOUSE_SOULCORE_REPO or Settings → SoulCore repo folder"));

        var normalizedRelative = relativeScript.Replace('\\', Path.DirectorySeparatorChar);
        var script = Path.Combine(RepoRoot, normalizedRelative);
        if (!File.Exists(script))
            return Task.FromResult(LocalStackActionResult.Fail($"missing script: {script}"));

        var args = new List<string>
        {
            "-NoProfile",
            "-ExecutionPolicy", "Bypass",
            "-File", script
        };
        args.AddRange(extraArgs);
        return RunProcessAsync("powershell.exe", args, RepoRoot, ct, wait);
    }

    private Task<LocalStackActionResult> RunPowerShellInlineAsync(string scriptBody, CancellationToken ct)
    {
        if (RepoRoot is null)
            return Task.FromResult(LocalStackActionResult.Fail("repo root not found"));

        // Embed working directory into the script so $PSScriptRoot-style paths work via Set-Location.
        var wrapped = $"Set-Location -LiteralPath '{RepoRoot.Replace("'", "''")}';\n" + scriptBody;
        var args = new List<string>
        {
            "-NoProfile",
            "-ExecutionPolicy", "Bypass",
            "-Command", wrapped
        };
        return RunProcessAsync("powershell.exe", args, RepoRoot, ct, wait: true);
    }

    private static async Task<LocalStackActionResult> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> args,
        string workingDirectory,
        CancellationToken ct,
        bool wait)
    {
        try
        {
            var resolvedExe = ResolveWindowsExecutable(fileName) ?? fileName;
            var psi = new ProcessStartInfo
            {
                FileName = resolvedExe,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                // Detached scripts (ALLSTOP, restart-stack) write more than a pipe buffer.
                // Leave their output attached to nothing so they cannot block on a full pipe.
                RedirectStandardOutput = wait,
                RedirectStandardError = wait,
                CreateNoWindow = true,
            };
            // Start Menu / Velopack launches often miss User PATH (dotnet).
            EnrichPathForStackTools(psi);
            foreach (var a in args)
                psi.ArgumentList.Add(a);

            using var proc = new Process { StartInfo = psi };
            if (!proc.Start())
                return LocalStackActionResult.Fail("failed to start process");

            if (!wait)
                return LocalStackActionResult.Succeed($"started PID {proc.Id} (detached)");

            try
            {
                var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
                var stderrTask = proc.StandardError.ReadToEndAsync(ct);
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                var stdout = await stdoutTask.ConfigureAwait(false);
                var stderr = await stderrTask.ConfigureAwait(false);
                var detail = TrimDetail(string.IsNullOrWhiteSpace(stdout) ? stderr : stdout);
                if (proc.ExitCode != 0)
                    return LocalStackActionResult.Fail(string.IsNullOrWhiteSpace(detail)
                        ? $"exit {proc.ExitCode}"
                        : detail);
                return LocalStackActionResult.Succeed(string.IsNullOrWhiteSpace(detail) ? "ok" : detail);
            }
            catch (OperationCanceledException)
            {
                // Cancel during Host start must not leave the script process orphaned.
                try
                {
                    if (!proc.HasExited)
                        proc.Kill(entireProcessTree: true);
                }
                catch
                {
                    /* best-effort */
                }

                return LocalStackActionResult.Fail("cancelled");
            }
        }
        catch (Exception ex)
        {
            return LocalStackActionResult.Fail(ex.Message);
        }
    }

    private static string? ResolveWindowsExecutable(string fileName)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        if (fileName.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("powershell", StringComparison.OrdinalIgnoreCase))
        {
            var systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var candidate = Path.Combine(systemRoot, "WindowsPowerShell", "v1.0", "powershell.exe");
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    private static void EnrichPathForStackTools(ProcessStartInfo psi)
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            var path = Environment.GetEnvironmentVariable("PATH") ?? "";
            var extras = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "dotnet"),
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Microsoft", "dotnet"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "WindowsPowerShell", "v1.0"),
            };
            var prefix = string.Join(Path.PathSeparator, extras.Where(Directory.Exists));
            if (string.IsNullOrEmpty(prefix))
                return;
            psi.Environment["PATH"] = prefix + Path.PathSeparator + path;
        }
        catch
        {
            // best-effort
        }
    }

    private static string TrimDetail(string raw)
    {
        var t = raw.Trim();
        if (t.Length <= 400)
            return t;
        return t[^400..];
    }

    /// <summary>
    /// Resolve checkout that contains ALLSTART.ps1 / SoulCore/.env.
    /// Order: configured path → HOUSE_SOULCORE_REPO → walk from BaseDirectory → common user folders.
    /// </summary>
    public static string? ResolveRepoRoot(string? configuredRepoRoot = null)
    {
        foreach (var candidate in EnumerateRepoRootCandidates(configuredRepoRoot))
        {
            if (LooksLikeRepoRoot(candidate))
                return Path.GetFullPath(candidate);
        }

        return null;
    }

    public static IEnumerable<string> EnumerateRepoRootCandidates(string? configuredRepoRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredRepoRoot))
            yield return configuredRepoRoot.Trim().Trim('"');

        var env = Environment.GetEnvironmentVariable(RepoRootEnvName);
        if (!string.IsNullOrWhiteSpace(env))
            yield return env.Trim().Trim('"');

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 12 && dir is not null; i++, dir = dir.Parent)
            yield return dir.FullName;

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile))
        {
            foreach (var name in new[]
                     {
                         "Soul_Core",
                         "SoulCore.AI",
                         "SoulCore",
                         Path.Combine("Documents", "Soul_Core"),
                         Path.Combine("Documents", "SoulCore.AI"),
                         Path.Combine("source", "SoulCore.AI"),
                         Path.Combine("src", "SoulCore.AI"),
                     })
            {
                yield return Path.Combine(profile, name);
            }
        }
    }

    public static bool LooksLikeRepoRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        try
        {
            if (!Directory.Exists(path))
                return false;
            var allstart = Path.Combine(path, "ALLSTART.ps1");
            var soulEnv = Path.Combine(path, "SoulCore", ".env");
            var hostCsproj = Path.Combine(path, "SoulCore", "SoulCore.Host", "SoulCore.Host.csproj");
            return File.Exists(allstart) || File.Exists(soulEnv) || File.Exists(hostCsproj);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose() => _http.Dispose();
}

public readonly record struct LocalStackActionResult(bool Ok, string Detail)
{
    public static LocalStackActionResult Succeed(string detail) => new(true, detail);
    public static LocalStackActionResult Fail(string detail) => new(false, detail);
}

public readonly record struct LocalStackEnsureResult(
    bool Ok,
    bool HostStarted,
    bool OllamaStarted,
    string Detail)
{
    public static LocalStackEnsureResult Succeed(bool hostStarted, bool ollamaStarted, string detail) =>
        new(true, hostStarted, ollamaStarted, detail);

    public static LocalStackEnsureResult Fail(string detail) =>
        new(false, false, false, detail);
}

/// <summary>PROP-16: snapshot of checkout vs upstream after fetch.</summary>
public readonly record struct LocalStackGitStatus(
    bool Ok,
    int Behind,
    int Ahead,
    bool Dirty,
    string? Upstream,
    string Detail)
{
    public static LocalStackGitStatus Unavailable(string detail) =>
        new(false, 0, 0, false, null, detail);
}
