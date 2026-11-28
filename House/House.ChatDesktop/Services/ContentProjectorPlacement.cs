using Avalonia;

namespace House.ChatDesktop.Services;

/// <summary>
/// Where the content projector opens, and whether the Presence slab should slide aside so both fit.
/// Coordinates are physical pixels.
/// </summary>
public readonly record struct ContentProjectorPlan(
    PixelPoint ProjectorPosition,
    int ProjectorWidthPx,
    int ProjectorHeightPx,
    PixelPoint? SlabPosition);

public static class ContentProjectorPlacement
{
    public static ContentProjectorPlan Arrange(
        PixelPoint ownerTopLeft,
        int ownerWidthPx,
        int ownerHeightPx,
        int desiredWidthPx,
        int desiredHeightPx,
        PixelRect workArea,
        int minWidthPx = 720)
    {
        const int gap = 16;
        const int margin = 12;

        var workRight = workArea.X + Math.Max(0, workArea.Width);
        var workBottom = workArea.Y + Math.Max(0, workArea.Height);
        var maxWidth = Math.Max(1, workArea.Width - margin * 2);
        var maxHeight = Math.Max(1, workArea.Height - margin * 2);
        var width = Math.Clamp(desiredWidthPx, 1, maxWidth);
        var height = Math.Clamp(desiredHeightPx, 1, maxHeight);

        var rightSpace = workRight - (ownerTopLeft.X + Math.Max(0, ownerWidthPx) + gap);
        if (rightSpace >= width)
        {
            return new ContentProjectorPlan(
                new PixelPoint(ownerTopLeft.X + Math.Max(0, ownerWidthPx) + gap, Clamp(ownerTopLeft.Y, height)),
                width,
                height,
                null);
        }

        var leftSpace = ownerTopLeft.X - workArea.X - gap;
        if (leftSpace >= width)
        {
            return new ContentProjectorPlan(
                new PixelPoint(ownerTopLeft.X - gap - width, Clamp(ownerTopLeft.Y, height)),
                width,
                height,
                null);
        }

        var packedWidth = Math.Min(width, workArea.Width - Math.Max(0, ownerWidthPx) - gap - margin * 2);
        if (packedWidth >= minWidthPx)
        {
            var slabX = workArea.X + margin;
            return new ContentProjectorPlan(
                new PixelPoint(slabX + Math.Max(0, ownerWidthPx) + gap, Clamp(ownerTopLeft.Y, height)),
                packedWidth,
                height,
                new PixelPoint(slabX, Clamp(ownerTopLeft.Y, Math.Max(1, ownerHeightPx))));
        }

        var centeredX = workArea.X + Math.Max(0, (workArea.Width - width) / 2);
        var centeredY = workArea.Y + Math.Max(0, (workArea.Height - height) / 2);
        return new ContentProjectorPlan(new PixelPoint(centeredX, centeredY), width, height, null);

        int Clamp(int y, int size)
        {
            if (y + size > workBottom - margin)
                y = Math.Max(workArea.Y, workBottom - size - margin);
            if (y < workArea.Y)
                y = workArea.Y;
            return y;
        }
    }
}
