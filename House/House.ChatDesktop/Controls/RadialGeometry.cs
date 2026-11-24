namespace House.ChatDesktop.Controls;

/// <summary>One wedge of the status radial, in popup-canvas DIP.</summary>
internal readonly record struct RadialSlot(
    double StartDeg,
    double EndDeg,
    double OrbX,
    double OrbY,
    double Diameter);

/// <summary>
/// Popup size and wedge placement. Layout space origin is the slab's upper-left
/// corner (+x into the slab, +y down).
/// </summary>
internal readonly record struct RadialLayout(
    double OriginX,
    double OriginY,
    double CenterX,
    double CenterY,
    double Width,
    double Height,
    double InnerRadius,
    double OuterRadius,
    double BottomDeg,
    double TopDeg,
    double CrownY,
    IReadOnlyList<RadialSlot> Slots);

/// <summary>
/// 270° ring whose edges lie on the slab's left border and top border.
/// The quarter inside the window (straight down through to straight right) is empty.
/// Screen angles: 0° = right, 90° = down, 180° = left, 270° = up.
/// </summary>
internal static class RadialGeometry
{
    internal const double LeftBorderDeg = 90;
    internal const double TopBorderDeg = 360;
    internal const double SweepDeg = TopBorderDeg - LeftBorderDeg;

    private const double GapDeg = 2.4;
    private const double Pad = 12;

    internal static RadialLayout Compute(int count, double leftDip, double aboveDip)
    {
        _ = aboveDip;
        count = Math.Max(1, count);
        var gaps = GapDeg * (count - 1);
        var wedge = gaps < SweepDeg ? (SweepDeg - gaps) / count : SweepDeg / count;
        var wedgeRad = wedge * Math.PI / 180.0;
        var step = count == 1 ? 0 : wedge + (gaps < SweepDeg ? GapDeg : 0);

        // Orb fills the wedge. 270° gives each service a wide enough slice
        // that the name can sit on the sphere.
        var diam = 68.0;
        var mid = (diam / 0.78) / wedgeRad;
        var inner = mid - diam * 0.60;
        var outer = mid + diam * 0.60;

        var room = Math.Max(148, leftDip - 10);
        if (outer + Pad > room)
        {
            var scale = room / (outer + Pad);
            diam *= scale;
            mid *= scale;
            inner = Math.Max(36, inner * scale);
            outer *= scale;
        }

        // Host (index 0) sits on the top border; the last service sits on the left border.
        var first = TopBorderDeg - wedge / 2;

        double minX = 0, minY = 0, maxX = 0, maxY = 0;
        var have = false;
        void Acc(double x, double y)
        {
            if (!have)
            {
                minX = maxX = x;
                minY = maxY = y;
                have = true;
                return;
            }

            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }

        void AccPolar(double radius, double deg)
        {
            var rad = deg * Math.PI / 180.0;
            Acc(radius * Math.Cos(rad), radius * Math.Sin(rad));
        }

        foreach (var deg in new[] { LeftBorderDeg, 180d, 270d, TopBorderDeg })
            AccPolar(outer + 2, deg);

        var draft = new (double Start, double End, double Ang)[count];
        for (var i = 0; i < count; i++)
        {
            var ang = first - i * step;
            var start = ang - wedge / 2;
            var end = ang + wedge / 2;
            draft[i] = (start, end, ang);
            AccPolar(outer + 2, start);
            AccPolar(outer + 2, end);
            AccPolar(Math.Max(4, inner - 2), start);
            AccPolar(Math.Max(4, inner - 2), end);
        }

        var width = Math.Max(32, maxX - minX + Pad * 2);
        var height = Math.Max(32, maxY - minY + Pad * 2);
        var originX = Pad - minX;
        var originY = Pad - minY;

        var slots = new RadialSlot[count];
        for (var i = 0; i < count; i++)
        {
            var rad = draft[i].Ang * Math.PI / 180.0;
            slots[i] = new RadialSlot(
                draft[i].Start,
                draft[i].End,
                originX + mid * Math.Cos(rad),
                originY + mid * Math.Sin(rad),
                diam);
        }

        return new RadialLayout(
            originX,
            originY,
            originX,
            originY,
            width,
            height,
            inner,
            outer,
            LeftBorderDeg,
            TopBorderDeg,
            -outer,
            slots);
    }
}

/// <summary>Service name drawn on an orb. Long names become a short capitalized abbreviation.</summary>
internal static class RadialCaptions
{
    internal static double FontSize(double diameter) =>
        Math.Clamp(Math.Round(diameter * 0.26), 14, 20);

    internal static string For(string label, double diameter)
    {
        var font = FontSize(diameter);
        var glyph = font * 0.56;
        var readable = diameter * 0.82;
        var maxChars = Math.Max(3, (int)Math.Floor(readable / glyph));
        if (label.Length <= maxChars)
            return label;

        return label switch
        {
            "Companion" => "COMP",
            "Inference" => "INF",
            "Unreal" => "UNRL",
            "ComfyUI" => "CFUI",
            "Mailbox" => "MAIL",
            "Voice" => "VOC",
            _ => Fallback(label, maxChars)
        };
    }

    private static string Fallback(string label, int maxChars)
    {
        var letters = new string(label.Where(char.IsLetterOrDigit).ToArray());
        if (letters.Length == 0)
            return label;
        if (letters.Length <= maxChars)
            return letters.ToUpperInvariant();
        return letters[..maxChars].ToUpperInvariant();
    }
}
