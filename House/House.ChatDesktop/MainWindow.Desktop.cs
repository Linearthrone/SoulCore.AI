using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using House.ChatDesktop.Services;

namespace House.ChatDesktop;

public partial class MainWindow
{
    private async Task RefreshDesktopViewAsync()
    {
        if (_desktopViewBusy) return;
        // Only poll while the VM drawer (which hosts What she saw) is open.
        if (_vmDrawer is not { IsVisible: true }) return;

        _desktopViewBusy = true;
        try
        {
            var wantEyes = _presencePane == PresenceDrawerPane.ThroughHerEyes;
            var snap = await _desktopView.GetAsync(includeImage: true, includeEyesImage: wantEyes).ConfigureAwait(true);
            ApplyDesktopView(snap);
            if (wantEyes || !snap.Reachable)
                ApplyEyesView(snap);
            await RefreshDesktopGalleryAsync(snap).ConfigureAwait(true);
        }
        finally
        {
            _desktopViewBusy = false;
        }
    }

    private void ApplyDesktopView(DesktopViewSnapshot snap)
    {
        if (DesktopViewActionText is null || DesktopViewMetaText is null) return;

        if (!snap.Reachable)
        {
            DesktopViewActionText.Text = snap.Detail ?? "Host unreachable";
            DesktopViewMetaText.Text = "Start SoulCore.Host to see her last capture.";
            if (DesktopViewPathText is not null)
                DesktopViewPathText.Text = "";
            if (DesktopViewImage is not null)
            {
                DesktopViewImage.Source = null;
                DesktopViewImage.IsVisible = false;
            }

            if (DesktopViewEmptyText is not null)
                DesktopViewEmptyText.IsVisible = true;
            _lastDesktopImageHash = null;
            _lastDesktopDiskPath = null;
            _lastDesktopGalleryDir = null;
            return;
        }

        if (!string.IsNullOrWhiteSpace(snap.Detail) && snap.Detail.StartsWith("HTTP", StringComparison.Ordinal))
        {
            DesktopViewActionText.Text = snap.Detail;
            return;
        }

        _lastDesktopDiskPath = snap.DiskPath;
        _lastDesktopGalleryDir = snap.GalleryDir;

        // A brand-new capture at the gallery head unpins inspection so Presence stays live.
        var newest = snap.Recent.Count > 0 ? snap.Recent[0].FileName : null;
        if (!string.IsNullOrWhiteSpace(_pinnedGalleryFileName)
            && !string.IsNullOrWhiteSpace(newest)
            && !string.IsNullOrWhiteSpace(_lastNewestGalleryFileName)
            && !string.Equals(newest, _lastNewestGalleryFileName, StringComparison.OrdinalIgnoreCase))
        {
            _pinnedGalleryFileName = null;
        }

        _lastNewestGalleryFileName = newest;

        // When operator pinned an older gallery frame, keep meta/path but do not overwrite the image.
        var showLiveImage = string.IsNullOrWhiteSpace(_pinnedGalleryFileName);

        if (showLiveImage)
        {
            _desktopImageWidth = snap.Width;
            _desktopImageHeight = snap.Height;
            _desktopCursorX = snap.CursorX;
            _desktopCursorY = snap.CursorY;
        }

        var sourceLabel = (snap.Source ?? "desktop").Trim().ToLowerInvariant() switch
        {
            "eyes" or "eye" => "Her eyes",
            "browser" => "Browser tab",
            _ => "Desktop"
        };

        var when = snap.UpdatedAt?.ToLocalTime().ToString("MMM d · h:mm:ss tt") ?? "—";
        if (DesktopViewStampText is not null)
            DesktopViewStampText.Text = snap.HasImage ? when : "No still yet";

        DesktopViewActionText.Text = string.IsNullOrWhiteSpace(snap.LastAction)
            ? "Waiting…"
            : $"{sourceLabel}: {snap.LastAction}";

        var soft = snap.SoftCursorRestore ? "agent/background" : "foreground ok";
        DesktopViewMetaText.Text = snap.HasImage
            ? $"{sourceLabel} · {snap.Width}×{snap.Height} · {soft} · {when}"
            : $"No capture yet · {soft}";

        if (DesktopViewPathText is not null)
        {
            DesktopViewPathText.Text = string.IsNullOrWhiteSpace(snap.DiskPath)
                ? (string.IsNullOrWhiteSpace(snap.GalleryDir) ? "" : snap.GalleryDir)
                : snap.DiskPath;
        }

        if (showLiveImage && snap.ImageBytes is { Length: > 0 })
        {
            var hash = $"{snap.ImageBytes.Length}:{snap.UpdatedAt:O}:{snap.Width}x{snap.Height}";
            if (!string.Equals(hash, _lastDesktopImageHash, StringComparison.Ordinal))
            {
                _lastDesktopImageHash = hash;
                ShowDesktopBitmap(snap.ImageBytes);
            }
        }
        else if (showLiveImage && DesktopViewEmptyText is not null && DesktopViewImage is not null)
        {
            DesktopViewEmptyText.IsVisible = true;
            DesktopViewImage.IsVisible = false;
        }

        PositionDesktopCursor(DesktopViewSurface, DesktopViewCursorLayer, DesktopViewCursor);
    }

    private void ApplyEyesView(DesktopViewSnapshot snap)
    {
        if (EyesStampText is null)
            return;

        if (!snap.Reachable)
        {
            EyesStampText.Text = "Start SoulCore.Host to see her eyes.";
            if (EyesImage is not null)
            {
                EyesImage.Source = null;
                EyesImage.IsVisible = false;
            }

            if (EyesEmptyText is not null)
                EyesEmptyText.IsVisible = true;
            _lastEyesImageHash = null;
            return;
        }

        if (snap.EyesImageBytes is not { Length: > 0 })
        {
            EyesStampText.Text = "No eye frame yet";
            if (EyesEmptyText is not null)
                EyesEmptyText.IsVisible = true;
            if (EyesImage is not null)
                EyesImage.IsVisible = false;
            return;
        }

        var when = snap.EyesUpdatedAt?.ToLocalTime().ToString("MMM d · h:mm:ss tt") ?? "—";
        var action = string.IsNullOrWhiteSpace(snap.EyesLastAction) ? "eye capture" : snap.EyesLastAction;
        EyesStampText.Text = $"{when} · {snap.EyesWidth}×{snap.EyesHeight} · {action}";

        var hash = $"{snap.EyesImageBytes.Length}:{snap.EyesUpdatedAt:O}:{snap.EyesWidth}x{snap.EyesHeight}";
        if (string.Equals(hash, _lastEyesImageHash, StringComparison.Ordinal))
            return;

        _lastEyesImageHash = hash;
        try
        {
            using var ms = new MemoryStream(snap.EyesImageBytes);
            var bmp = new Bitmap(ms);
            if (EyesImage is not null)
            {
                EyesImage.Source = bmp;
                EyesImage.IsVisible = true;
            }

            if (EyesEmptyText is not null)
                EyesEmptyText.IsVisible = false;
        }
        catch (Exception ex)
        {
            EyesStampText.Text = $"Image decode failed: {ex.Message}";
        }
    }

    private void ShowDesktopBitmap(byte[] imageBytes)
    {
        try
        {
            using var ms = new MemoryStream(imageBytes);
            var bmp = new Bitmap(ms);
            if (DesktopViewImage is not null)
            {
                DesktopViewImage.Source = bmp;
                DesktopViewImage.IsVisible = true;
            }

            if (DesktopViewEmptyText is not null)
                DesktopViewEmptyText.IsVisible = false;
        }
        catch (Exception ex)
        {
            if (DesktopViewActionText is not null)
                DesktopViewActionText.Text = $"Image decode failed: {ex.Message}";
        }
    }

    private async Task RefreshDesktopGalleryAsync(DesktopViewSnapshot snap)
    {
        if (DesktopViewGalleryPanel is null) return;

        var signature = string.Join("|", snap.Recent.Select(r => r.FileName));
        if (string.Equals(signature, _lastDesktopGallerySignature, StringComparison.Ordinal)
            && DesktopViewGalleryPanel.Children.Count == snap.Recent.Count)
            return;

        _lastDesktopGallerySignature = signature;
        DesktopViewGalleryPanel.Children.Clear();

        foreach (var item in snap.Recent.Take(24))
        {
            if (string.IsNullOrWhiteSpace(item.FileName))
                continue;

            var label = (item.CapturedAt?.ToLocalTime().ToString("h:mm:ss") ?? "?")
                + " "
                + ShortSource(item.Source);
            var btn = new Button
            {
                Classes = { "chrome" },
                Content = label,
                FontSize = 10,
                Padding = new Thickness(6, 2),
                Tag = item
            };
            ToolTip.SetTip(btn, item.Path ?? item.FileName);
            btn.Click += DesktopViewGalleryItem_Click;
            DesktopViewGalleryPanel.Children.Add(btn);
        }

        await Task.CompletedTask;
    }

    private static string ShortSource(string? source) =>
        (source ?? "desktop").Trim().ToLowerInvariant() switch
        {
            "eyes" or "eye" => "eyes",
            "browser" => "tab",
            _ => "desk"
        };

    private async void DesktopViewGalleryItem_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DesktopViewGalleryItem item })
            return;
        if (string.IsNullOrWhiteSpace(item.FileName))
            return;

        _pinnedGalleryFileName = item.FileName;
        _lastDesktopDiskPath = item.Path ?? _lastDesktopDiskPath;
        if (DesktopViewPathText is not null)
            DesktopViewPathText.Text = item.Path ?? item.FileName;
        if (DesktopViewActionText is not null)
            DesktopViewActionText.Text =
                $"Gallery: {ShortSource(item.Source)} · {item.Action ?? item.FileName} (pinned — click Folder live / wait for new capture to unpin)";

        var bytes = await _desktopView.GetGalleryImageAsync(item.FileName).ConfigureAwait(true);
        if (bytes is { Length: > 0 })
        {
            _desktopImageWidth = item.Width > 0 ? item.Width : _desktopImageWidth;
            _desktopImageHeight = item.Height > 0 ? item.Height : _desktopImageHeight;
            _desktopCursorX = null;
            _desktopCursorY = null;
            _lastDesktopImageHash = $"gallery:{item.FileName}:{bytes.Length}";
            ShowDesktopBitmap(bytes);
            PositionDesktopCursor(DesktopViewSurface, DesktopViewCursorLayer, DesktopViewCursor);
        }
    }

    private void DesktopViewOpenFile_Click(object? sender, RoutedEventArgs e)
    {
        var path = _lastDesktopDiskPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            if (DesktopViewActionText is not null)
                DesktopViewActionText.Text = "No screenshot file on disk yet.";
            return;
        }

        TryShellOpen(path);
    }

    private void DesktopViewOpenFolder_Click(object? sender, RoutedEventArgs e)
    {
        // Unpin gallery preview so live captures resume.
        _pinnedGalleryFileName = null;

        var dir = _lastDesktopGalleryDir;
        if (string.IsNullOrWhiteSpace(dir) && !string.IsNullOrWhiteSpace(_lastDesktopDiskPath))
            dir = System.IO.Path.GetDirectoryName(_lastDesktopDiskPath);

        if (string.IsNullOrWhiteSpace(dir))
        {
            dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SoulCore",
                "scratch",
                "presence-gallery");
        }

        // PROP-4 SEC: Folder opens scratch gallery only — never memory-sight copies.
        var memorySight = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SoulCore",
            "memory",
            "sight");
        if (!string.IsNullOrWhiteSpace(dir)
            && dir.StartsWith(memorySight, StringComparison.OrdinalIgnoreCase))
        {
            dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SoulCore",
                "scratch",
                "presence-gallery");
        }

        try
        {
            Directory.CreateDirectory(dir);
        }
        catch
        {
            // open attempt still useful if it exists
        }

        if (!Directory.Exists(dir))
        {
            if (DesktopViewActionText is not null)
                DesktopViewActionText.Text = "Gallery folder not found yet (no captures).";
            return;
        }

        TryShellOpen(dir);
    }

    private async void DesktopViewCopyPath_Click(object? sender, RoutedEventArgs e)
    {
        var path = _lastDesktopDiskPath;
        if (string.IsNullOrWhiteSpace(path))
            path = _lastDesktopGalleryDir;
        if (string.IsNullOrWhiteSpace(path))
            return;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
            return;

        await clipboard.SetTextAsync(path).ConfigureAwait(true);
        if (DesktopViewActionText is not null)
            DesktopViewActionText.Text = "Path copied.";
    }

    private static void TryShellOpen(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch
        {
            // ignore — UI already shows path text
        }
    }

    private void DesktopViewSurface_SizeChanged(object? sender, SizeChangedEventArgs e) =>
        PositionDesktopCursor(DesktopViewSurface, DesktopViewCursorLayer, DesktopViewCursor);

    private void PositionDesktopCursor(Control? surface, Canvas? layer, Ellipse? cursor)
    {
        if (surface is null || layer is null || cursor is null) return;

        if (_desktopCursorX is not int cx || _desktopCursorY is not int cy
            || _desktopImageWidth <= 0 || _desktopImageHeight <= 0)
        {
            layer.IsVisible = false;
            return;
        }

        var bounds = surface.Bounds;
        if (bounds.Width <= 1 || bounds.Height <= 1)
        {
            layer.IsVisible = false;
            return;
        }

        var scale = Math.Min(bounds.Width / _desktopImageWidth, bounds.Height / _desktopImageHeight);
        var drawW = _desktopImageWidth * scale;
        var drawH = _desktopImageHeight * scale;
        var offsetX = (bounds.Width - drawW) / 2;
        var offsetY = (bounds.Height - drawH) / 2;

        var left = offsetX + (cx * scale) - (cursor.Width / 2);
        var top = offsetY + (cy * scale) - (cursor.Height / 2);
        Canvas.SetLeft(cursor, left);
        Canvas.SetTop(cursor, top);
        layer.IsVisible = true;
        layer.Width = bounds.Width;
        layer.Height = bounds.Height;
    }
}
