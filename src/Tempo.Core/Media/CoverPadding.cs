namespace Tempo.Core.Media;

/// <summary>The part of a cover image that holds the picture, in pixels.</summary>
public readonly record struct CoverArea(int X, int Y, int Width, int Height);

/// <summary>
/// Finds the real picture inside a cover that was padded to a standard shape: video sites put vertical videos on a
/// widescreen canvas with plain bars at the sides, and widescreen ones on a 4:3 canvas with bars above and below.
/// Anything that might be part of the design, such as a square album cover with a plain background, is left whole.
/// </summary>
public static class CoverPadding
{
    /// <summary>How far a pixel may be from its bar's colour; covers are small, recompressed images.</summary>
    private const int BarNoise = 12;

    /// <summary>How much a bar's colour may drift from one line to the next.</summary>
    private const int BarDrift = 4;

    /// <param name="bgra">Pixels with 4 bytes each and no padding between rows.</param>
    public static CoverArea FindPicture(ReadOnlySpan<byte> bgra, int width, int height)
    {
        var whole = new CoverArea(0, 0, width, height);
        if (width < 16 || height < 16 || bgra.Length < width * height * 4)
            return whole;

        var ratio = (double)width / height;
        if (ratio > 1.2)
        {
            var bar = BarSize(new Lines(bgra, width, height, columns: true));
            var picture = (double)(width - 2 * bar) / height;
            if (bar > 0 && picture is > 0.45 and < 1.1)
                return new CoverArea(bar, 0, width - 2 * bar, height);
        }
        if (ratio is > 1.2 and < 1.5)
        {
            var bar = BarSize(new Lines(bgra, width, height, columns: false));
            var picture = (double)width / Math.Max(1, height - 2 * bar);
            if (bar > 0 && picture is > 1.6 and < 2.5)
                return new CoverArea(0, bar, width, height - 2 * bar);
        }
        return whole;
    }

    /// <summary>The thickness of the matching bars at both ends, or 0.</summary>
    private static int BarSize(Lines lines)
    {
        var near = CountPlain(lines, 0, 1);
        var far = CountPlain(lines, lines.Count - 1, -1);
        // The picture's own edge can be plain too (a dark scene), so the thinner bar is the true one.
        var bar = Math.Min(near, far);
        if (bar < 2 || bar * 2 >= lines.Count)
            return 0;
        // A picture starts with a straight edge along most of the line. An object on a plain background doesn't.
        var isEdge = near == bar && StartsPicture(lines, bar - 1, bar + 1)
                     || far == bar && StartsPicture(lines, lines.Count - bar, lines.Count - bar - 2);
        // One more line drops the blend of bar and picture left by scaling.
        return isEdge ? bar + 1 : 0;
    }

    private static int CountPlain(Lines lines, int start, int step)
    {
        var count = 0;
        (int B, int G, int R)? previous = null;
        for (var line = start; line >= 0 && line < lines.Count; line += step, count++)
        {
            var mean = lines.Mean(line);
            if (previous is { } p && Distance(mean, p) > BarDrift)
                break;
            var outliers = 0;
            for (var i = 0; i < lines.Length; i++)
                if (Distance(lines[line, i], mean) > BarNoise)
                    outliers++;
            if (outliers > lines.Length / 50)
                break;
            previous = mean;
        }
        return count;
    }

    private static bool StartsPicture(Lines lines, int barLine, int pictureLine)
    {
        var changed = 0;
        for (var i = 0; i < lines.Length; i++)
            if (Distance(lines[barLine, i], lines[pictureLine, i]) > BarNoise)
                changed++;
        return changed * 2 >= lines.Length;
    }

    private static int Distance((int B, int G, int R) a, (int B, int G, int R) b) =>
        Math.Max(Math.Abs(a.B - b.B), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.R - b.R)));

    /// <summary>The image as a series of columns or rows, so both directions share the same code.</summary>
    private readonly ref struct Lines(ReadOnlySpan<byte> bgra, int width, int height, bool columns)
    {
        private readonly ReadOnlySpan<byte> _bgra = bgra;

        public int Count => columns ? width : height;

        public int Length => columns ? height : width;

        public (int B, int G, int R) this[int line, int position]
        {
            get
            {
                var at = (columns ? position * width + line : line * width + position) * 4;
                return (_bgra[at], _bgra[at + 1], _bgra[at + 2]);
            }
        }

        public (int B, int G, int R) Mean(int line)
        {
            var (b, g, r) = (0, 0, 0);
            for (var i = 0; i < Length; i++)
            {
                var pixel = this[line, i];
                (b, g, r) = (b + pixel.B, g + pixel.G, r + pixel.R);
            }
            return (b / Length, g / Length, r / Length);
        }
    }
}
