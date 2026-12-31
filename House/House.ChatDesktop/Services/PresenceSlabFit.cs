using Avalonia;

namespace House.ChatDesktop.Services;

/// <summary>
/// Fits the Presence slab to a monitor working area.
/// <see cref="Screen"/> working areas are physical pixels; window Width/Height are DIPs.
/// </summary>
public static class PresenceSlabFit
{
    public const double MarginDip = 16;
    public const double ProjectorDesignWidth = 1180;
    public const double ProjectorDesignHeight = 780;

    /// <summary>Win32 default overlapped HWND size is 75% of the screen.</summary>
    public const double Win32DefaultHwndFraction = 0.75;
    public const double Win32DefaultHwndToleranceDip = 8;

    public static double ResolveScaling(double desktopScaling, double screenScaling)
    {
        if (desktopScaling > 0.1)
            return desktopScaling;
        if (screenScaling > 0.1)
            return screenScaling;
        return 1.0;
    }

    /// <summary>
    /// True when <paramref name="heightDip"/> already fits the working area.
    /// 996 DIP on a 1380 px / 125% work area must return true.
    /// </summary>
    public static bool FitsWorkingArea(double widthDip, double heightDip, PixelRect workAreaPx, double scaling)
    {
        scaling = ResolveScaling(scaling, 0);
        var maxWidth = workAreaPx.Width / scaling - MarginDip;
        var maxHeight = workAreaPx.Height / scaling - MarginDip;
        return widthDip <= maxWidth && heightDip <= maxHeight;
    }

    public static bool TryShrinkToFit(
        double widthDip,
        double heightDip,
        double minWidthDip,
        double minHeightDip,
        PixelRect workAreaPx,
        double scaling,
        out double fittedWidthDip,
        out double fittedHeightDip)
    {
        fittedWidthDip = widthDip;
        fittedHeightDip = heightDip;
        if (FitsWorkingArea(widthDip, heightDip, workAreaPx, scaling))
            return false;

        scaling = ResolveScaling(scaling, 0);
        var maxHeight = Math.Max(minHeightDip, workAreaPx.Height / scaling - MarginDip);
        var height = Math.Max(minHeightDip, Math.Min(heightDip, maxHeight));
        var width = Math.Max(minWidthDip, LocalUiSettings.WidthForHeight(height));
        height = Math.Max(height, LocalUiSettings.HeightForWidth(width));
        if (width > workAreaPx.Width / scaling - MarginDip)
        {
            width = Math.Max(minWidthDip, workAreaPx.Width / scaling - MarginDip);
            height = Math.Max(minHeightDip, LocalUiSettings.HeightForWidth(width));
        }

        fittedWidthDip = width;
        fittedHeightDip = height;
        return Math.Abs(width - widthDip) > 0.5 || Math.Abs(height - heightDip) > 0.5;
    }

    /// <summary>
    /// Hidden Win32 HWNDs can keep a default 75%-of-screen size (3840 px / 3072 DIP
    /// on a 5120-wide desk at 125%) even after XAML sets 1180×780. Compare DIP
    /// window size to a DIP work-area fraction and snap that default HWND back
    /// to the design size. NaN and below-min sizes also return the design size.
    /// Work-area fitting stays in <see cref="ContentProjectorPlacement.Arrange"/>.
    /// </summary>
    public static (double Width, double Height) NormalizeProjectorDipSize(
        double widthDip,
        double heightDip,
        double minWidthDip,
        double minHeightDip,
        PixelRect workAreaPx,
        double scaling)
    {
        scaling = ResolveScaling(scaling, 0);
        var workWidthDip = workAreaPx.Width / scaling;

        if (LooksLikeWin32DefaultHwnd(widthDip, workWidthDip))
            return (ProjectorDesignWidth, ProjectorDesignHeight);

        if (IsUnusableProjectorDip(widthDip, minWidthDip))
            widthDip = ProjectorDesignWidth;
        if (IsUnusableProjectorDip(heightDip, minHeightDip))
            heightDip = ProjectorDesignHeight;

        return (widthDip, heightDip);
    }

    private static bool IsUnusableProjectorDip(double sizeDip, double minDip) =>
        double.IsNaN(sizeDip) || double.IsInfinity(sizeDip) || sizeDip < minDip;

    private static bool LooksLikeWin32DefaultHwnd(double widthDip, double workWidthDip)
    {
        if (workWidthDip <= 0 || double.IsNaN(widthDip) || double.IsInfinity(widthDip))
            return false;

        var defaultWidthDip = workWidthDip * Win32DefaultHwndFraction;
        return Math.Abs(widthDip - defaultWidthDip) <= Win32DefaultHwndToleranceDip;
    }
}
