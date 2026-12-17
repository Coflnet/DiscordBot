namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <summary>Shapes of the letters of Montserrat (SIL Open Font License), the font of SkyCrypt, in any size</summary>
internal sealed class SmoothFont
{
    /// <param name="Left">First column with ink, from the position of the letter</param>
    /// <param name="Alpha">How much of each pixel is covered, row by row</param>
    /// <param name="Columns">Sums of the columns of it</param>
    internal sealed record Glyph(char Char, bool IsBold, double Advance, int Left, int Width, float[] Alpha, float[] Columns, float Ink);

    /// <summary>Letters can start at a part of a pixel</summary>
    internal const int Phases = 4;
    // the image has one row per weight, every letter is in a cell with its position and base line at the same place
    private const int EmSize = 64, CellWidth = 96, CellHeight = 80, OriginX = 16, BaseLine = 62;
    private const double Above = 0.95, Below = 0.28;
    /// <summary>Width of every letter from space to ~ in thousandths of the size, semi bold and bold</summary>
    private static readonly int[][] Advances =
    [
        [277, 277, 414, 711, 629, 859, 707, 219, 348, 348, 418, 590, 242, 387, 242, 371, 672, 383, 582, 582, 680, 586, 629, 609, 652, 629, 242, 242, 590, 590, 590, 582,
         1035, 750, 762, 719, 824, 672, 637, 773, 809, 320, 527, 730, 598, 953, 809, 844, 727, 844, 730, 629, 602, 789, 730, 1145, 691, 660, 664, 352, 371, 352, 590, 500,
         602, 605, 688, 582, 688, 621, 367, 695, 684, 289, 297, 637, 289, 1055, 684, 645, 688, 688, 422, 516, 426, 680, 578, 918, 574, 578, 531, 371, 305, 371, 590],
        [281, 289, 438, 719, 637, 879, 727, 230, 355, 359, 434, 598, 262, 387, 262, 391, 680, 391, 590, 594, 688, 594, 637, 621, 660, 637, 262, 262, 598, 598, 598, 590,
         1035, 766, 766, 723, 824, 672, 641, 770, 809, 328, 543, 738, 605, 953, 809, 844, 730, 844, 734, 637, 617, 789, 746, 1164, 715, 676, 672, 367, 391, 367, 602, 500,
         602, 617, 691, 590, 691, 633, 387, 699, 691, 301, 309, 656, 301, 1051, 691, 656, 691, 691, 430, 531, 434, 688, 598, 938, 594, 598, 543, 391, 309, 391, 598]
    ];
    private static readonly Lazy<Pixels> Sheet = new(() =>
    {
        using var stream = typeof(SmoothFont).Assembly.GetManifestResourceStream("montserrat.png")!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return Pixels.Load(copy.ToArray())!;
    });

    internal double Size { get; }
    /// <summary>Rows above the base line</summary>
    internal int Ascent { get; }
    internal int Height { get; }
    /// <summary>All letters for each phase</summary>
    internal IReadOnlyList<Glyph[]> Glyphs { get; }

    internal SmoothFont(double size, bool isUpperCase)
    {
        Size = size;
        Ascent = (int)Math.Ceiling(size * Above);
        Height = Ascent + (int)Math.Ceiling(size * Below);
        Glyphs = Enumerable.Range(0, Phases).Select(phase => (
            from weight in Enumerable.Range(0, Advances.Length)
            from index in Enumerable.Range(1, Advances[0].Length - 1)
            let letter = (char)(' ' + index)
            where !isUpperCase || !char.IsLower(letter)
            select Render(letter, weight, index, (double)phase / Phases)).ToArray()).ToList();
    }

    private Glyph Render(char letter, int weight, int index, double shift)
    {
        var scale = EmSize / Size;
        int first = (int)Math.Floor(-OriginX / scale), width = (int)Math.Ceiling(CellWidth / scale) + 1;
        var alpha = new float[width * Height];
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < width; x++)
                alpha[y * width + x] = Average(index * CellWidth, weight * CellHeight, OriginX + (first + x - shift) * scale, BaseLine + (y - Ascent) * scale, scale);
        var columns = Enumerable.Range(0, width).Where(x => Enumerable.Range(0, Height).Any(y => alpha[y * width + x] > 0.1f)).ToList();
        int left = columns[0], inkWidth = columns[^1] + 1 - left;
        var cropped = new float[inkWidth * Height];
        for (var y = 0; y < Height; y++)
            Array.Copy(alpha, y * width + left, cropped, y * inkWidth, inkWidth);
        return new(letter, weight == 1, Advances[weight][index] / 1000d * Size, first + left, inkWidth, cropped,
            Enumerable.Range(0, inkWidth).Select(x => Enumerable.Range(0, Height).Sum(y => cropped[y * inkWidth + x])).ToArray(), cropped.Sum());
    }

    /// <summary>Average of a square in one cell, pixels that are only partly in it count less</summary>
    private static float Average(int cellX, int cellY, double x, double y, double size)
    {
        var sheet = Sheet.Value;
        double sum = 0;
        for (var row = Math.Max(0, (int)Math.Floor(y)); row < Math.Min(CellHeight, y + size); row++)
        {
            var height = Math.Min(row + 1, y + size) - Math.Max(row, y);
            for (var column = Math.Max(0, (int)Math.Floor(x)); column < Math.Min(CellWidth, x + size); column++)
                sum += height * (Math.Min(column + 1, x + size) - Math.Max(column, x)) * sheet[cellX + column, cellY + row].R;
        }
        return (float)(sum / (size * size * 255));
    }
}
