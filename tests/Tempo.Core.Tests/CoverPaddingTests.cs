using Tempo.Core.Media;

namespace Tempo.Core.Tests;

public class CoverPaddingTests
{
    private static CoverArea Find(int width, int height, Func<int, int, int> gray)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var value = (byte)gray(x, y);
                pixels.AsSpan((y * width + x) * 4, 4).Fill(value);
            }
        return CoverPadding.FindPicture(pixels, width, height);
    }

    /// <summary>A busy stand-in for a photo, always far from the bar colours used here.</summary>
    private static int Photo(int x, int y) => 130 + (x * 37 + y * 59) % 110;

    [Fact]
    public void Vertical_video_on_a_widescreen_canvas_loses_its_side_bars()
    {
        // Bars with slight noise and drift, as in a recompressed thumbnail.
        var area = Find(150, 83, (x, y) => x is >= 51 and < 98 ? Photo(x, y) : 88 + (x + y) % 3);
        Assert.Equal((52, 0, 46, 83), (area.X, area.Y, area.Width, area.Height));
    }

    [Fact]
    public void Plain_picture_edge_does_not_widen_the_bars()
    {
        // The scene's left side is as black as the bars, so only the right bar shows its real size.
        var area = Find(160, 90, (x, y) => x is >= 70 and < 105 ? Photo(x, y) : 0);
        Assert.Equal(56, area.X);
        Assert.Equal(48, area.Width);
    }

    [Fact]
    public void Widescreen_video_on_a_4_to_3_canvas_loses_its_top_and_bottom_bars()
    {
        var area = Find(160, 120, (x, y) => y is >= 15 and < 105 ? Photo(x, y) : 0);
        Assert.Equal(new CoverArea(0, 16, 160, 88), area);
    }

    [Theory]
    [InlineData(160, 90)]
    [InlineData(90, 160)]
    [InlineData(120, 120)]
    [InlineData(160, 120)]
    public void Unpadded_picture_is_left_whole(int width, int height) =>
        Assert.Equal(new CoverArea(0, 0, width, height), Find(width, height, Photo));

    [Fact]
    public void Square_cover_with_a_plain_background_is_left_whole() =>
        Assert.Equal(new CoverArea(0, 0, 120, 120), Find(120, 120, (x, y) => x is >= 40 and < 80 ? Photo(x, y) : 20));

    [Fact]
    public void Object_on_a_plain_widescreen_background_is_left_whole() =>
        Assert.Equal(new CoverArea(0, 0, 160, 90),
            Find(160, 90, (x, y) => (x - 80) * (x - 80) + (y - 45) * (y - 45) < 35 * 35 ? Photo(x, y) : 20));

    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    public void Single_colour_is_left_whole(int gray) =>
        Assert.Equal(new CoverArea(0, 0, 160, 90), Find(160, 90, (_, _) => gray));
}
