using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using House.ChatDesktop.Services;
using Velopack;

namespace House.ChatDesktop;

public partial class MainWindow
{
    private PresenceUpdateService? _updates;
    private UpdateInfo? _pendingUpdate;
    private bool _updateBusy;
    private bool _stackRestartBusy;

    private void InitPresenceUpdates()
    {
        _updates = new PresenceUpdateService(_uiSettings.UpdateFeedUrl);
        if (UpdateVersionBox is not null)
            UpdateVersionBox.Text = _updates.CurrentVersion;
        if (UpdateFeedBox is not null)
            UpdateFeedBox.Text = _updates.FeedDescription;
        if (UpdateStatusText is not null)
        {
            UpdateStatusText.Text = _updates.IsInstalled
                ? "Installed build — Update pulls Host + Presence (Velopack) when a presence-v* release exists."
                : "Unpackaged build — Host update still runs; Presence pack needs Setup.exe. Use pack-presence.ps1 -Publish.";
        }

        RefreshBuildVersionChrome(hostVersion: null);
        // One status pass only — concurrent CheckForUpdates raced _updateBusy and
        // made the Settings Check button appear to do nothing.
        _ = RefreshUpdateStatusAsync(
            showToastIfAvailable: _updates.IsInstalled,
            fromButton: false);
    }

    private void RefreshBuildVersionChrome(string? hostVersion)
    {
        var presence = _updates?.CurrentVersion ?? "—";
        var host = string.IsNullOrWhiteSpace(hostVersion) ? "—" : hostVersion.Trim();
        if (BuildVersionsText is not null)
            BuildVersionsText.Text = $"Presence {presence} · Host {host}";
        if (UpdateHostVersionBox is not null)
            UpdateHostVersionBox.Text = host;
        Title = $"House Victoria — Presence {presence}";
    }

    private async void UpdateCheck_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await RefreshUpdateStatusAsync(showToastIfAvailable: true, fromButton: true);
        }
        catch (Exception ex)
        {
            _updateBusy = false;
            SetUpdateUiBusy(false, $"Update check failed: {ex.Message}");
        }
    }

    private async void UpdateNow_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await RunFullUpdatePipelineAsync();
        }
        catch (Exception ex)
        {
            _updateBusy = false;
            SetUpdateUiBusy(false, $"Update failed: {ex.Message}");
            ShowUpdateToast($"Update failed: {ex.Message}", showAction: false);
        }
    }

    private async void RestartStack_Click(object? sender, RoutedEventArgs e) =>
        await RunRestartStackAsync();

    private async void UpdateApply_Click(object? sender, RoutedEventArgs e)
    {
        if (_updateBusy || _stackRestartBusy || _updates is null || _pendingUpdate is null)
            return;

        _updateBusy = true;
        SetUpdateUiBusy(true, "Downloading update…");
        try
        {
            var result = await _updates.DownloadAndApplyAsync(
                _pendingUpdate,
                progress => Dispatcher.UIThread.Post(() =>
                {
                    if (UpdateStatusText is not null)
                        UpdateStatusText.Text = $"Downloading… {progress}%";
                }));

            SetUpdateStatus(result.Message);
            if (!result.Ok)
                ShowUpdateToast(result.Message, showAction: false);
        }
        finally
        {
            _updateBusy = false;
            SetUpdateUiBusy(false, null);
        }
    }

    private void UpdateToastDismiss_Click(object? sender, RoutedEventArgs e)
    {
        if (UpdateToastBar is not null)
            UpdateToastBar.IsVisible = false;
    }

    /// <summary>Settings "Check for updates" — status only (git + Host /health + Presence feed).</summary>
    private async Task RefreshUpdateStatusAsync(bool showToastIfAvailable, bool fromButton)
    {
        if (_updates is null)
            return;

        if (_updateBusy || _stackRestartBusy)
        {
            if (fromButton)
                SetUpdateStatus("Already checking…");
            return;
        }

        _updateBusy = true;
        await Dispatcher.UIThread.InvokeAsync(() =>
            SetUpdateUiBusy(true, fromButton ? "Checking for updates…" : null));
        try
        {
            using var gitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var git = await _stack.GetGitStatusAsync(gitTimeout.Token).ConfigureAwait(false);
            var gitDetail = DescribeGitStatus(git);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (UpdateGitStatusBox is not null)
                    UpdateGitStatusBox.Text = gitDetail;
            });

            var health = await _health.ProbeAsync().ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
                RefreshBuildVersionChrome(health.HostVersion));

            var result = await _updates.CheckAsync().ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
                ApplyUpdateCheckResult(result, showToastIfAvailable, fromButton));
        }
        catch (Exception ex)
        {
            SetUpdateStatus($"Update check failed: {ex.Message}");
            if (fromButton)
                ShowUpdateToast($"Update check failed: {ex.Message}", showAction: false);
        }
        finally
        {
            _updateBusy = false;
            // PROP-22: SetUpdateUiBusy touches controls — must stay on the UI thread
            // after ConfigureAwait(false) work above.
            await Dispatcher.UIThread.InvokeAsync(() => SetUpdateUiBusy(false, null));
        }
    }

    /// <summary>Quiet Presence-only check (optional callers).</summary>
    private async Task CheckForUpdatesAsync(bool showToastIfAvailable, bool fromButton)
    {
        if (_updates is null)
            return;

        if (_updateBusy || _stackRestartBusy)
        {
            if (fromButton)
                SetUpdateStatus("Already checking…");
            return;
        }

        _updateBusy = true;
        try
        {
            var result = await _updates.CheckAsync().ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
                ApplyUpdateCheckResult(result, showToastIfAvailable, fromButton));
        }
        finally
        {
            _updateBusy = false;
        }
    }

    /// <summary>
    /// PROP-16: git pull-if-behind → Host rebuild/restart → Presence Velopack apply last.
    /// </summary>
    private async Task RunFullUpdatePipelineAsync()
    {
        if (_updateBusy || _stackRestartBusy || _updates is null)
            return;

        _updateBusy = true;
        SetUpdateUiBusy(true, "Starting update…");
        try
        {
            if (_stack.RepoRoot is null)
            {
                var msg =
                    "SoulCore repo not found. Set HOUSE_SOULCORE_REPO or Presence Settings → SoulCore repo folder " +
                    "(the folder that contains ALLSTART.ps1), then try Update again.";
                SetUpdateStatus(msg);
                ShowUpdateToast(msg, showAction: false);
                return;
            }

            SetUpdateStatus("Checking git…");
            using var gitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var git = await _stack.GetGitStatusAsync(gitTimeout.Token).ConfigureAwait(false);
            var gitDetail = DescribeGitStatus(git);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (UpdateGitStatusBox is not null)
                    UpdateGitStatusBox.Text = gitDetail;
            });

            if (!git.Ok)
            {
                SetUpdateStatus(gitDetail);
                ShowUpdateToast(gitDetail, showAction: false);
                return;
            }

            var skipPull = false;
            if (git.Behind > 0)
            {
                var pullOk = await ConfirmOnUiAsync(
                    $"Checkout is behind upstream by {git.Behind} commit(s).\n\nPull with git pull --ff-only?",
                    "Update — git pull").ConfigureAwait(true);
                if (!pullOk)
                {
                    if (git.Dirty)
                    {
                        var skip = await ConfirmOnUiAsync(
                            "Pull skipped. Working tree is dirty — continue Host rebuild from disk without pulling?",
                            "Update — skip pull").ConfigureAwait(true);
                        if (!skip)
                        {
                            SetUpdateStatus("Update cancelled (pull declined).");
                            return;
                        }

                        skipPull = true;
                    }
                    else
                    {
                        var skip = await ConfirmOnUiAsync(
                            "Pull skipped. Continue Host rebuild from current disk state?",
                            "Update — skip pull").ConfigureAwait(true);
                        if (!skip)
                        {
                            SetUpdateStatus("Update cancelled (pull declined).");
                            return;
                        }

                        skipPull = true;
                    }
                }
                else if (git.Dirty)
                {
                    // Warn: ff-only may still fail if dirty conflicts — try pull; on fail offer skip.
                }

                if (!skipPull)
                {
                    SetUpdateStatus("git pull --ff-only…");
                    var pull = await _stack.PullAsync().ConfigureAwait(false);
                    if (!pull.Ok)
                    {
                        var continueAnyway = await ConfirmOnUiAsync(
                            $"Pull failed (no force / no hard reset):\n{pull.Detail}\n\n" +
                            "Skip pull and continue Host rebuild from disk?",
                            "Update — pull failed").ConfigureAwait(true);
                        if (!continueAnyway)
                        {
                            SetUpdateStatus($"Update stopped: {pull.Detail}");
                            ShowUpdateToast(pull.Detail, showAction: false);
                            return;
                        }
                    }
                    else
                    {
                        SetUpdateStatus($"Pulled: {pull.Detail}");
                    }
                }
            }
            else if (git.Dirty)
            {
                SetUpdateStatus("Git up to date (working tree dirty) — rebuilding Host from disk.");
            }

            var progress = new Progress<string>(msg =>
                Dispatcher.UIThread.Post(() => SetUpdateStatus(msg)));
            SetUpdateStatus("Updating Host…");
            var host = await _stack.UpdateHostAsync(progress: progress).ConfigureAwait(false);
            if (!host.Ok)
            {
                SetUpdateStatus(host.Detail);
                ShowUpdateToast(host.Detail, showAction: false);
                return;
            }

            var health = await _health.ProbeAsync().ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
                RefreshBuildVersionChrome(health.HostVersion));

            SetUpdateStatus("Checking Presence feed…");
            var presence = await _updates.CheckAsync().ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
                ApplyUpdateCheckResult(presence, showToastIfAvailable: false, fromButton: true));

            if (presence.Status == PresenceUpdateCheckResult.Kind.Available && presence.Update is not null)
            {
                var apply = await ConfirmOnUiAsync(
                    $"{presence.Message}\n\nDownload & restart Presence now? (Host update already finished.)",
                    "Update — Presence").ConfigureAwait(true);
                if (apply)
                {
                    SetUpdateStatus("Downloading Presence update…");
                    var applied = await _updates.DownloadAndApplyAsync(
                        presence.Update,
                        p => Dispatcher.UIThread.Post(() =>
                        {
                            if (UpdateStatusText is not null)
                                UpdateStatusText.Text = $"Downloading… {p}%";
                        })).ConfigureAwait(false);
                    SetUpdateStatus(applied.Message);
                    if (!applied.Ok)
                        ShowUpdateToast(applied.Message, showAction: false);
                    return;
                }
            }

            var done = presence.Status switch
            {
                PresenceUpdateCheckResult.Kind.Available =>
                    $"Host updated. Presence update available — use Download & restart when ready. ({host.Detail})",
                PresenceUpdateCheckResult.Kind.DevBuild or PresenceUpdateCheckResult.Kind.FeedEmpty =>
                    $"Host updated. {presence.Message}",
                PresenceUpdateCheckResult.Kind.UpToDate =>
                    $"Host + Presence up to date. {host.Detail}",
                _ => $"Host updated. Presence: {presence.Message}"
            };
            SetUpdateStatus(done);
            ShowUpdateToast(done, showAction: presence.Status == PresenceUpdateCheckResult.Kind.Available);
        }
        catch (Exception ex)
        {
            SetUpdateStatus($"Update failed: {ex.Message}");
            ShowUpdateToast($"Update failed: {ex.Message}", showAction: false);
        }
        finally
        {
            _updateBusy = false;
            SetUpdateUiBusy(false, null);
        }
    }

    private async Task RunRestartStackAsync()
    {
        if (_updateBusy || _stackRestartBusy)
            return;

        var ok = await ConfirmOnUiAsync(
            "This will stop Presence and bring the full stack back up (ALLSTOP → ALLSTART).\n\nContinue?",
            "Restart stack").ConfigureAwait(true);
        if (!ok)
            return;

        _stackRestartBusy = true;
        SetUpdateUiBusy(true, "Restarting stack…");
        try
        {
            if (_stack.RepoRoot is null)
            {
                var msg =
                    "SoulCore repo not found. Set HOUSE_SOULCORE_REPO or Presence Settings → SoulCore repo folder.";
                SetUpdateStatus(msg);
                ShowUpdateToast(msg, showAction: false);
                return;
            }

            var result = await _stack.RestartStackAsync().ConfigureAwait(false);
            if (!result.Ok)
            {
                SetUpdateStatus(result.Detail);
                ShowUpdateToast(result.Detail, showAction: false);
                return;
            }

            SetUpdateStatus("Restarting stack… Presence will exit when ALLSTOP runs.");
            ShowUpdateToast("Restarting stack…", showAction: false);
        }
        finally
        {
            _stackRestartBusy = false;
            SetUpdateUiBusy(false, null);
        }
    }

    private void ApplyUpdateCheckResult(PresenceUpdateCheckResult result, bool showToastIfAvailable, bool fromButton)
    {
        _pendingUpdate = result.Update;
        if (UpdateApplyButton is not null)
            UpdateApplyButton.IsEnabled = result.Status == PresenceUpdateCheckResult.Kind.Available;
        if (UpdateVersionBox is not null && !string.IsNullOrWhiteSpace(result.CurrentVersion))
            UpdateVersionBox.Text = result.CurrentVersion;

        SetUpdateStatus(result.Message);

        if (UpdateAvailableMark is not null)
        {
            UpdateAvailableMark.IsVisible = result.Status == PresenceUpdateCheckResult.Kind.Available;
            ToolTip.SetTip(
                UpdateAvailableMark,
                result.Status == PresenceUpdateCheckResult.Kind.Available
                    ? $"{result.Message} — open Settings → System"
                    : "Update available — open Settings → System");
        }

        if (result.Status == PresenceUpdateCheckResult.Kind.Available && showToastIfAvailable)
            ShowUpdateToast(result.Message, showAction: true);
        else if (showToastIfAvailable && fromButton
                 && result.Status is PresenceUpdateCheckResult.Kind.Failed
                     or PresenceUpdateCheckResult.Kind.FeedEmpty
                     or PresenceUpdateCheckResult.Kind.DevBuild
                     or PresenceUpdateCheckResult.Kind.UpToDate)
            ShowUpdateToast(result.Message, showAction: false);
    }

    private void ShowUpdateToast(string message, bool showAction)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ShowUpdateToast(message, showAction));
            return;
        }

        if (UpdateToastBar is null || UpdateToastText is null)
            return;
        UpdateToastText.Text = message;
        if (UpdateToastActionButton is not null)
            UpdateToastActionButton.IsVisible = showAction;
        UpdateToastBar.IsVisible = true;
    }

    private void SetUpdateStatus(string message)
    {
        // Git/Host work resumes off the UI thread (ConfigureAwait(false)).
        // Writing the label from there throws and async void kills Presence.
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetUpdateStatus(message));
            return;
        }

        if (UpdateStatusText is not null)
            UpdateStatusText.Text = message;
    }

    private static string DescribeGitStatus(LocalStackGitStatus git)
    {
        if (git.Ok)
            return git.Detail;
        if (git.Detail.Contains("cancelled", StringComparison.OrdinalIgnoreCase))
            return "Git status timed out. Fetch took too long — check the network, then try again.";
        return git.Detail;
    }

    private void SetUpdateUiBusy(bool busy, string? status)
    {
        // PROP-22: callers often resume after ConfigureAwait(false); marshal control touches.
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetUpdateUiBusy(busy, status));
            return;
        }

        var enable = !busy;
        if (UpdateCheckButton is not null)
            UpdateCheckButton.IsEnabled = enable;
        if (UpdateNowButton is not null)
            UpdateNowButton.IsEnabled = enable;
        if (RestartStackButton is not null)
            RestartStackButton.IsEnabled = enable;
        if (NavUpdate is not null)
            NavUpdate.IsEnabled = enable;
        if (NavRestartStack is not null)
            NavRestartStack.IsEnabled = enable;
        if (UpdateApplyButton is not null && !busy)
            UpdateApplyButton.IsEnabled = _pendingUpdate is not null;
        else if (UpdateApplyButton is not null && busy)
            UpdateApplyButton.IsEnabled = false;
        if (status is not null)
            SetUpdateStatus(status);
    }

    private async Task<bool> ConfirmOnUiAsync(string message, string caption)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return await ConfirmYesNoAsync(message, caption).ConfigureAwait(true);

        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!OperatingSystem.IsWindows())
                return false;
            const uint flags = 0x00000004 | 0x00000020 | 0x00040000;
            return MessageBoxW(IntPtr.Zero, message, caption, flags) == 6;
        });
    }

    private static Task<bool> ConfirmYesNoAsync(string message, string caption)
    {
        if (OperatingSystem.IsWindows())
        {
            // MB_YESNO | MB_ICONQUESTION | MB_TOPMOST
            const uint flags = 0x00000004 | 0x00000020 | 0x00040000;
            var result = MessageBoxW(IntPtr.Zero, message, caption, flags);
            // IDYES = 6
            return Task.FromResult(result == 6);
        }

        // Non-Windows (CI/dev): auto-decline destructive confirms so agents never nuke a checkout.
        return Task.FromResult(false);
    }

    private static void ShowNotice(string message, string caption)
    {
        if (!OperatingSystem.IsWindows())
            return;
        // MB_OK | MB_ICONWARNING | MB_TOPMOST
        const uint flags = 0x00000000 | 0x00000030 | 0x00040000;
        MessageBoxW(IntPtr.Zero, message, caption, flags);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
