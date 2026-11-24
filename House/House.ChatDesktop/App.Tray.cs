using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Threading;
using House.ChatDesktop.Services;

namespace House.ChatDesktop;

public partial class App
{
    private TrayIcon? _tray;

    private void AttachTrayIcon(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            var shutdown = new NativeMenuItem("Full Shutdown");
            shutdown.Click += (_, _) => DispatchTray(window => window.FullShutdownFromTrayAsync());
            var reboot = new NativeMenuItem("Reboot");
            reboot.Click += (_, _) => DispatchTray(window => window.RebootFromTrayAsync());

            var menu = new NativeMenu();
            menu.Items.Add(shutdown);
            menu.Items.Add(reboot);

            using var iconStream = AssetLoader.Open(new Uri("avares://House.ChatDesktop/Assets/soulcore.ico"));
            _tray = new TrayIcon
            {
                Icon = new WindowIcon(iconStream),
                ToolTipText = "Soul Core",
                IsVisible = true,
                Menu = menu,
            };
            _tray.Clicked += (_, _) => ShowMainFromTray();
            TrayIcon.SetIcons(this, new TrayIcons { _tray });

            desktop.Exit += (_, _) =>
            {
                if (_tray is null)
                    return;
                _tray.IsVisible = false;
                _tray.Dispose();
                _tray = null;
            };
            PresenceStartupLog.Write("Tray icon attached");
        }
        catch (Exception ex)
        {
            PresenceStartupLog.WriteException("Tray icon", ex);
        }
    }

    internal void SetTrayVisible(bool visible)
    {
        if (_tray is not null)
            _tray.IsVisible = visible;
    }

    private void DispatchTray(Func<MainWindow, Task> action)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop
                || desktop.MainWindow is not MainWindow window)
                return;

            try
            {
                await action(window).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                PresenceStartupLog.WriteException("Tray action", ex);
            }
        });
    }

    private void ShowMainFromTray()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop
                || desktop.MainWindow is not Window window)
                return;

            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            window.Show();
            window.Activate();
        });
    }
}
