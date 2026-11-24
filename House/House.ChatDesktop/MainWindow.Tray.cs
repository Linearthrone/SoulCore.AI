using System.Threading;
using Avalonia;
using House.ChatDesktop.Services;

namespace House.ChatDesktop;

public partial class MainWindow
{
    private int _trayActionBusy;

    public Task FullShutdownFromTrayAsync() =>
        RunTrayStackActionAsync(
            "Full Shutdown",
            "This runs ALLSTOP and stops the full local stack, including Presence.\n\nContinue?",
            () => _stack.StopStackAsync());

    public Task RebootFromTrayAsync() =>
        RunTrayStackActionAsync(
            "Reboot",
            "This will stop Presence and bring the full stack back up (ALLSTOP → ALLSTART).\n\nContinue?",
            () => _stack.RestartStackAsync());

    private async Task RunTrayStackActionAsync(
        string caption,
        string confirm,
        Func<Task<LocalStackActionResult>> action)
    {
        if (Interlocked.CompareExchange(ref _trayActionBusy, 1, 0) != 0)
            return;

        try
        {
            var ok = await ConfirmYesNoAsync(confirm, caption).ConfigureAwait(true);
            if (!ok)
                return;

            if (_stack.RepoRoot is null)
            {
                ShowNotice(
                    "SoulCore repo not found. Set HOUSE_SOULCORE_REPO or Presence Settings → SoulCore repo folder.",
                    caption);
                return;
            }

            (Application.Current as App)?.SetTrayVisible(false);
            var result = await action().ConfigureAwait(true);
            if (!result.Ok)
            {
                (Application.Current as App)?.SetTrayVisible(true);
                ShowNotice(string.IsNullOrWhiteSpace(result.Detail) ? "Failed." : result.Detail, caption);
            }
        }
        catch (Exception ex)
        {
            (Application.Current as App)?.SetTrayVisible(true);
            ShowNotice(ex.Message, caption);
        }
        finally
        {
            Interlocked.Exchange(ref _trayActionBusy, 0);
        }
    }
}
