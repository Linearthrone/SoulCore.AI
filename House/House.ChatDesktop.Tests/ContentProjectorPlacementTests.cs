using Avalonia;
using House.ChatDesktop.Services;
using Xunit;

namespace House.ChatDesktop.Tests;

public class ContentProjectorPlacementTests
{
    [Fact]
    public void Arrange_ParksToTheRightWhenThatSideIsFree()
    {
        var plan = ContentProjectorPlacement.Arrange(
            new PixelPoint(40, 80),
            ownerWidthPx: 460,
            ownerHeightPx: 996,
            desiredWidthPx: 1180,
            desiredHeightPx: 780,
            new PixelRect(0, 0, 2560, 1440));

        Assert.Equal(516, plan.ProjectorPosition.X);
        Assert.Equal(80, plan.ProjectorPosition.Y);
        Assert.Equal(1180, plan.ProjectorWidthPx);
        Assert.Null(plan.SlabPosition);
    }

    [Fact]
    public void Arrange_SlidesTheSlabLeftWhenACenteredSlabWouldBeCovered()
    {
        var plan = ContentProjectorPlacement.Arrange(
            new PixelPoint(730, 40),
            ownerWidthPx: 460,
            ownerHeightPx: 996,
            desiredWidthPx: 1180,
            desiredHeightPx: 780,
            new PixelRect(0, 0, 1920, 1080));

        Assert.NotNull(plan.SlabPosition);
        Assert.Equal(12, plan.SlabPosition.Value.X);
        Assert.Equal(12 + 460 + 16, plan.ProjectorPosition.X);
        Assert.Equal(1180, plan.ProjectorWidthPx);
        Assert.True(plan.ProjectorPosition.X + plan.ProjectorWidthPx <= 1920);
    }

    [Fact]
    public void Arrange_CentersWhenTheDeskCannotHoldBoth()
    {
        var plan = ContentProjectorPlacement.Arrange(
            new PixelPoint(20, 20),
            ownerWidthPx: 460,
            ownerHeightPx: 700,
            desiredWidthPx: 1180,
            desiredHeightPx: 780,
            new PixelRect(0, 0, 1100, 800));

        Assert.Null(plan.SlabPosition);
        Assert.True(plan.ProjectorWidthPx <= 1100 - 24);
        Assert.True(plan.ProjectorPosition.X >= 0);
        Assert.True(plan.ProjectorPosition.Y >= 0);
    }
}
