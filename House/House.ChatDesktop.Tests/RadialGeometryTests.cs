using House.ChatDesktop.Controls;

namespace House.ChatDesktop.Tests;

public class RadialGeometryTests
{
    [Fact]
    public void EightServices_Wrap270Degrees_FromLeftBorderToTopBorder()
    {
        var layout = RadialGeometry.Compute(8, leftDip: 640, aboveDip: 160);

        Assert.Equal(8, layout.Slots.Count);
        Assert.Equal(RadialGeometry.LeftBorderDeg, layout.BottomDeg);
        Assert.Equal(RadialGeometry.TopBorderDeg, layout.TopDeg);
        Assert.Equal(270, layout.TopDeg - layout.BottomDeg);
        Assert.Equal(layout.Slots[0].StartDeg, layout.TopDeg - (layout.Slots[0].EndDeg - layout.Slots[0].StartDeg), 0);
        Assert.Equal(layout.TopDeg, layout.Slots[0].EndDeg, 3);
        Assert.Equal(layout.BottomDeg, layout.Slots[^1].StartDeg, 3);

        var band = layout.OuterRadius - layout.InnerRadius;
        Assert.True(layout.Slots[0].Diameter > band * 0.55, "orbs should fill the wedge");

        foreach (var slot in layout.Slots)
        {
            var radius = slot.Diameter / 2;
            Assert.InRange(slot.OrbX - radius, -1, layout.Width + 1);
            Assert.InRange(slot.OrbX + radius, -1, layout.Width + 1);
            Assert.InRange(slot.OrbY - radius, -1, layout.Height + 1);
            Assert.InRange(slot.OrbY + radius, -1, layout.Height + 1);

            var x = slot.OrbX - layout.OriginX;
            var y = slot.OrbY - layout.OriginY;
            Assert.False(x > 18 && y > 18, $"orb center ({x:0.#}, {y:0.#}) is inside the slab");
        }

        var hostY = layout.Slots[0].OrbY - layout.OriginY;
        var lastY = layout.Slots[^1].OrbY - layout.OriginY;
        Assert.True(hostY < 0, "Host should sit along the top border, above the corner");
        Assert.True(lastY > 0, "the last service should sit along the left border, below the corner");
    }

    [Fact]
    public void ShortHeadroom_KeepsThe270DegreeWrap()
    {
        var layout = RadialGeometry.Compute(8, leftDip: 480, aboveDip: 36);

        Assert.Equal(270, layout.TopDeg - layout.BottomDeg);
        Assert.Equal(8, layout.Slots.Count);
        foreach (var slot in layout.Slots)
        {
            Assert.InRange(slot.OrbX, -1, layout.Width + 1);
            Assert.InRange(slot.OrbY, -1, layout.Height + 1);
        }
    }

    [Fact]
    public void Captions_StayReadable_AndAbbreviateLongNames()
    {
        var layout = RadialGeometry.Compute(8, leftDip: 640, aboveDip: 160);
        var diam = layout.Slots[0].Diameter;

        Assert.True(RadialCaptions.FontSize(diam) >= 14);
        Assert.Equal("Host", RadialCaptions.For("Host", diam));
        Assert.Equal("VM", RadialCaptions.For("VM", diam));
        Assert.Equal("Voice", RadialCaptions.For("Voice", diam));
        Assert.Equal("COMP", RadialCaptions.For("Companion", diam));
        Assert.Equal("INF", RadialCaptions.For("Inference", diam));
        Assert.Equal("UNRL", RadialCaptions.For("Unreal", diam));
        Assert.Equal("CFUI", RadialCaptions.For("ComfyUI", diam));
        Assert.Equal("MAIL", RadialCaptions.For("Mailbox", diam));
    }
}
