namespace Coflnet.DiscordBot.ScreenshotSearch;

internal readonly record struct Rgb(byte R, byte G, byte B)
{
    internal int Max => Math.Max(R, Math.Max(G, B));
    internal int Min => Math.Min(R, Math.Min(G, B));
    internal double Saturation => Max == 0 ? 0 : (Max - Min) / (double)Max;

    /// <summary>0-360, meaningless for greys</summary>
    internal double Hue
    {
        get
        {
            double range = Max - Min;
            if (range == 0)
                return 0;
            var hue = Max == R ? (G - B) / range : Max == G ? 2 + (B - R) / range : 4 + (R - G) / range;
            return (hue * 60 + 360) % 360;
        }
    }
}

/// <summary>
/// A screenshot reduced to one cell per game pixel. The game draws everything on a coarse grid (the gui scale), undoing
/// that makes every letter look the same no matter the gui scale or if the screenshot was resized afterwards.
/// </summary>
internal sealed class TooltipImage
{
    private const int MinEdge = 40;
    private const double MinScale = 1.5, MaxScale = 12;
    /// <summary>Text of other sizes has a lot of edges off the grid, real grids score 0.7 and up</summary>
    private const double MinGridScore = 0.30;

    private readonly Rgb[] cells;
    internal int Width { get; }
    internal int Height { get; }
    internal double Scale { get; }

    internal Rgb this[int x, int y] => cells[y * Width + x];

    private readonly byte[] rgb;
    private readonly int pixelWidth, pixelHeight;
    private readonly double startX, startY, scaleY;

    private TooltipImage(byte[] rgb, int width, int height, double startX, double startY, double scaleX, double scaleY)
    {
        (this.rgb, pixelWidth, pixelHeight, this.startX, this.startY, Scale, this.scaleY) = (rgb, width, height, startX, startY, scaleX, scaleY);
        Width = (int)((width - startX) / scaleX);
        Height = (int)((height - startY) / scaleY);
        cells = new Rgb[Width * Height];
        for (var row = 0; row < Height; row++)
            for (var column = 0; column < Width; column++)
                cells[row * Width + column] = Sample(rgb, width, startX + column * scaleX, startY + row * scaleY, scaleX, scaleY);
    }

    /// <summary>The same image with the grid moved right by a part of a game pixel, text behind some symbols is not aligned</summary>
    internal TooltipImage Shifted(double part) => new(rgb, pixelWidth, pixelHeight, startX + part * Scale, startY, Scale, scaleY);

    /// <summary>A single pixel of the screenshot at a part of a game pixel, some symbols are drawn with twice the details</summary>
    internal Rgb PixelAt(double x, double y)
    {
        int column = (int)(startX + x * Scale), row = (int)(startY + y * scaleY);
        if (column < 0 || row < 0 || column >= pixelWidth || row >= pixelHeight)
            return default;
        var i = (row * pixelWidth + column) * 3;
        return new(rgb[i], rgb[i + 1], rgb[i + 2]);
    }

    internal static TooltipImage FromPixels(byte[] rgb, int width, int height, CancellationToken token = default)
    {
        var horizontal = new double[width - 1];
        var vertical = new double[height - 1];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 3;
                if (x < width - 1)
                    horizontal[x] += Edge(rgb, i, i + 3);
                if (y < height - 1)
                    vertical[y] += Edge(rgb, i, i + width * 3);
            }
        var (scaleX, startX) = FindGrid(horizontal, token);
        var (scaleY, startY) = FindGrid(vertical, token);
        // both directions are always scaled the same, otherwise one of them is a coincidence
        if (Math.Abs(scaleX - scaleY) > scaleX * 0.03)
            (scaleX, startX, scaleY, startY) = (1, 0, 1, 0);

        return new(rgb, width, height, startX, startY, scaleX, scaleY);
    }

    private static int Edge(byte[] rgb, int a, int b)
    {
        var difference = Math.Max(Math.Abs(rgb[a] - rgb[b]), Math.Max(Math.Abs(rgb[a + 1] - rgb[b + 1]), Math.Abs(rgb[a + 2] - rgb[b + 2])));
        return difference < MinEdge ? 0 : difference;
    }

    /// <summary>
    /// Finds the distance at which edges repeat. A finer grid (half, a third) fits just as well, so the coarsest good one wins.
    /// </summary>
    private static (double Scale, double Start) FindGrid(double[] edges, CancellationToken token)
    {
        var total = edges.Sum();
        if (total == 0)
            return (1, 0);
        var positions = Enumerable.Range(0, edges.Length).Where(i => edges[i] > 0).ToArray();
        var candidates = new List<(double Score, double Scale, double Start)>();
        for (var scale = MinScale; scale <= MaxScale; scale += scale * scale / (8 * edges.Length))
        {
            token.ThrowIfCancellationRequested();
            double real = 0, imaginary = 0;
            foreach (var position in positions)
            {
                var (sin, cos) = Math.SinCos(2 * Math.PI * position / scale);
                real += edges[position] * cos;
                imaginary += edges[position] * sin;
            }
            var start = (Math.Atan2(imaginary, real) * scale / (2 * Math.PI) + 1 + scale) % scale;
            candidates.Add((Math.Sqrt(real * real + imaginary * imaginary) / total, scale, start));
        }
        var limit = Math.Max(MinGridScore, candidates.Max(c => c.Score) * 0.85);
        var good = candidates.Where(c => c.Score >= limit).ToList();
        if (good.Count == 0)
            return (1, 0);
        var coarsest = good.Max(c => c.Scale);
        var best = good.Where(c => c.Scale > coarsest * 0.95).MaxBy(c => c.Score);
        return (best.Scale, best.Start > best.Scale - 0.25 ? 0 : best.Start);
    }

    // text has to fill half of the cell, the average would blur high resolution fonts
    private static Rgb Sample(byte[] rgb, int width, double x, double y, double scaleX, double scaleY)
    {
        // For small resized text the median often includes the shadow. Interpolate at the cell center.
        if (scaleX < 3 && Math.Abs(scaleX - Math.Round(scaleX)) > 0.02)
        {
            var cx = x + (scaleX - 1) / 2;
            var cy = y + (scaleY - 1) / 2;
            var index = ((int)cy * width + (int)cx) * 3;
            var fx = cx - (int)cx;
            var fy = cy - (int)cy;
            double Mix(int i) => rgb[i] * (1 - fx) + rgb[i + 3] * fx;
            byte Channel(int i) => (byte)Math.Round(Mix(index + i) * (1 - fy) + Mix(index + i + 3 * width) * fy);
            return new(Channel(0), Channel(1), Channel(2));
        }
        var inset = scaleX >= 3 ? 0.15 : 0;
        int x0 = (int)Math.Round(x + scaleX * inset), x1 = Math.Max(x0 + 1, (int)Math.Round(x + scaleX * (1 - inset)));
        int y0 = (int)Math.Round(y + scaleY * inset), y1 = Math.Max(y0 + 1, (int)Math.Round(y + scaleY * (1 - inset)));
        x1 = Math.Min(x1, width);
        y1 = Math.Min(y1, rgb.Length / 3 / width);
        Span<(int Brightness, int Index)> pixels = stackalloc (int, int)[Math.Max(1, (x1 - x0) * (y1 - y0))];
        var count = 0;
        for (var py = y0; py < y1; py++)
            for (var px = x0; px < x1; px++)
            {
                var i = (py * width + px) * 3;
                pixels[count++] = (rgb[i] + rgb[i + 1] + rgb[i + 2], i);
            }
        if (count == 0)
            return default;
        pixels = pixels[..count];
        pixels.Sort();
        var median = pixels[count / 2].Index;
        return new(rgb[median], rgb[median + 1], rgb[median + 2]);
    }
}
