namespace SoulCore.Inference.Tools.Desktop;

/// <summary>
/// Image-pixel mapping for the Shadow primary monitor.
/// The model sees a JPEG whose long edge is at most <see cref="MaxLongEdge"/>.
/// </summary>
public static class ShadowDeskCoordMap
{
    public const int MaxLongEdge = 1920;

    public static (int Width, int Height) Fit(int screenWidth, int screenHeight)
    {
        if (screenWidth <= 0 || screenHeight <= 0)
            return (Math.Max(screenWidth, 0), Math.Max(screenHeight, 0));

        var longEdge = Math.Max(screenWidth, screenHeight);
        if (longEdge <= MaxLongEdge)
            return (screenWidth, screenHeight);

        var scale = MaxLongEdge / (double)longEdge;
        return (
            Math.Max(1, (int)Math.Round(screenWidth * scale)),
            Math.Max(1, (int)Math.Round(screenHeight * scale)));
    }

    public static (int ScreenX, int ScreenY) ToScreen(
        int x,
        int y,
        int imageWidth,
        int imageHeight,
        int screenWidth,
        int screenHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
            return (x, y);

        return (
            (int)Math.Round(x * (double)screenWidth / imageWidth),
            (int)Math.Round(y * (double)screenHeight / imageHeight));
    }

    public static bool Inside(int x, int y, int imageWidth, int imageHeight) =>
        imageWidth > 0 && imageHeight > 0 && x >= 0 && y >= 0 && x < imageWidth && y < imageHeight;

    public static string OutsideImage(int x, int y, int imageWidth, int imageHeight) =>
        $"coordinates ({x},{y}) are outside the image ({imageWidth}x{imageHeight})";
}
