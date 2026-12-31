using Avalonia;
using House.ChatDesktop.Services;
using Xunit;

namespace House.ChatDesktop.Tests;

public class PresenceSlabFitTests
{
    private static readonly PixelRect UltrawideWork = new(0, 0, 5120, 1380);

    [Fact]
    public void DefaultSlab_Fits_125Percent_Ultrawide_WorkArea()
    {
        Assert.True(PresenceSlabFit.FitsWorkingArea(460, 996, UltrawideWork, 1.25));
        Assert.False(PresenceSlabFit.TryShrinkToFit(
            460, 996, 360, 780, UltrawideWork, 1.25, out var w, out var h));
        Assert.Equal(460, w);
        Assert.Equal(996, h);
    }

    [Fact]
    public void DefaultSlab_Fits_WhenScalingIsOneOnA1104TallWorkArea()
    {
        // 996 DIP fits a 1104 px work area when scaling is 1. Double-dividing 1104 by 1.25
        // is the shrink bug; with correct 1380 px / 1.25 the default slab still fits.
        var dipLooking = new PixelRect(0, 0, 4096, 1104);
        Assert.True(PresenceSlabFit.FitsWorkingArea(460, 996, dipLooking, 1.0));
        Assert.False(PresenceSlabFit.FitsWorkingArea(460, 996, dipLooking, 1.25));
    }

    [Fact]
    public void Shrinks_OnlyWhenTheSlabTrulyDoesNotFit()
    {
        var shortDesk = new PixelRect(0, 0, 1280, 800);
        Assert.False(PresenceSlabFit.FitsWorkingArea(460, 996, shortDesk, 1.0));
        Assert.True(PresenceSlabFit.TryShrinkToFit(
            460, 996, 360, 780, shortDesk, 1.0, out var w, out var h));
        Assert.True(h < 996);
        Assert.True(h <= 800 - PresenceSlabFit.MarginDip + 1);
        Assert.Equal(LocalUiSettings.HeightForWidth(w), h, 0);
    }

    [Fact]
    public void NormalizeProjector_Rejects3840PxDefaultHwndAsDipAt125Percent()
    {
        // 3840×1010 px hidden HWND at 125% reports 3072×808 DIP.
        var (w, h) = PresenceSlabFit.NormalizeProjectorDipSize(
            3072, 808, 920, 600, UltrawideWork, 1.25);
        Assert.Equal(PresenceSlabFit.ProjectorDesignWidth, w);
        Assert.Equal(PresenceSlabFit.ProjectorDesignHeight, h);
    }

    [Fact]
    public void NormalizeProjector_KeepsDesignSize()
    {
        var (w, h) = PresenceSlabFit.NormalizeProjectorDipSize(
            1180, 780, 920, 600, UltrawideWork, 1.25);
        Assert.Equal(1180, w);
        Assert.Equal(780, h);
    }

    [Fact]
    public void NormalizeProjector_KeepsDesignSizeOn1920DeskAtScaleOne()
    {
        var desk = new PixelRect(0, 0, 1920, 1080);
        var (w, h) = PresenceSlabFit.NormalizeProjectorDipSize(
            1180, 780, 920, 600, desk, 1.0);
        Assert.Equal(1180, w);
        Assert.Equal(780, h);
    }

    [Fact]
    public void NormalizeProjector_RejectsWin32DefaultHwndOn1920Desk()
    {
        var desk = new PixelRect(0, 0, 1920, 1080);
        var (w, h) = PresenceSlabFit.NormalizeProjectorDipSize(
            1440, 810, 920, 600, desk, 1.0);
        Assert.Equal(PresenceSlabFit.ProjectorDesignWidth, w);
        Assert.Equal(PresenceSlabFit.ProjectorDesignHeight, h);
    }

    [Fact]
    public void NormalizeProjector_KeepsOperatorResizeUpToWorkArea()
    {
        var (w, h) = PresenceSlabFit.NormalizeProjectorDipSize(
            2000, 900, 920, 600, UltrawideWork, 1.25);
        Assert.Equal(2000, w);
        Assert.Equal(900, h);

        var desk = new PixelRect(0, 0, 1920, 1080);
        (w, h) = PresenceSlabFit.NormalizeProjectorDipSize(
            1400, 800, 920, 600, desk, 1.0);
        Assert.Equal(1400, w);
        Assert.Equal(800, h);
    }

    [Fact]
    public void NormalizeProjector_LeavesWorkAreaFitToArrange()
    {
        var desk = new PixelRect(0, 0, 1920, 1080);
        var (w, h) = PresenceSlabFit.NormalizeProjectorDipSize(
            2500, 1000, 920, 600, desk, 1.0);
        Assert.Equal(2500, w);
        Assert.Equal(1000, h);
    }

    [Fact]
    public void NormalizeProjector_RejectsNanAndBelowMin()
    {
        var (w, h) = PresenceSlabFit.NormalizeProjectorDipSize(
            double.NaN, 780, 920, 600, UltrawideWork, 1.25);
        Assert.Equal(PresenceSlabFit.ProjectorDesignWidth, w);
        Assert.Equal(780, h);

        (w, h) = PresenceSlabFit.NormalizeProjectorDipSize(
            1180, 400, 920, 600, UltrawideWork, 1.25);
        Assert.Equal(1180, w);
        Assert.Equal(PresenceSlabFit.ProjectorDesignHeight, h);
    }
}
