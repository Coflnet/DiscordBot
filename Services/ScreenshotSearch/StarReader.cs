namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <summary>Counts the upgrade stars behind the name of an item</summary>
internal static class StarReader
{
    internal const string UnknownMasterStars = "6-10";
    private const int StarsPerColor = 5, MaxGap = 18, Height = 16;
    internal const int NumberSize = 15;

    // the symbols of the numbers 1 to 5 in a filled circle, two characters are one game pixel (GNU Unifont)
    internal static readonly string[] Numbers =
    [
        """
        .....#####.....
        ...#########...
        ..###########..
        .#######.#####.
        .######..#####.
        ######...######
        #######..######
        #######..######
        #######..######
        #######..######
        .######..#####.
        .######..#####.
        ..###########..
        ...#########...
        .....#####.....
        """,
        """
        .....#####.....
        ...#########...
        ..###########..
        .####.....####.
        .###.......###.
        ####..###..####
        #########..####
        #######...#####
        #####...#######
        ####..#########
        .###.......###.
        .###.......###.
        ..###########..
        ...#########...
        .....#####.....
        """,
        """
        .....#####.....
        ...#########...
        ..###########..
        .####.....####.
        .###.......###.
        ####..###..####
        #########..####
        #######...#####
        #########..####
        ####..###..####
        .###.......###.
        .####.....####.
        ..###########..
        ...#########...
        .....#####.....
        """,
        """
        .....#####.....
        ...#########...
        ..###########..
        .#######...###.
        .######....###.
        ######..#..####
        #####..##..####
        ####..###..####
        ###.........###
        ###.........###
        .########..###.
        .########..###.
        ..###########..
        ...#########...
        .....#####.....
        """,
        """
        .....#####.....
        ...#########...
        ..###########..
        .###.......###.
        .###.......###.
        ####..#########
        ####......#####
        ####.......####
        #########..####
        ####..###..####
        .###.......###.
        .####.....####.
        ..###########..
        ...#########...
        .....#####.....
        """
    ];

    /// <returns>Value for the stars filter, null without stars</returns>
    internal static string? Read(TooltipReader.Run title, TooltipImage image)
    {
        // the symbols are drawn with half game pixels, without them two stars have no gap between them
        Rgb Pixel(int x, int y) => image.PixelAt((x + 0.5) / 2, title.Y + (y + 0.5) / 2);
        var colors = new List<Rgb>();
        var end = title.End * 2;
        var last = 0;
        for (var x = end; x < image.Width * 2 && x - end <= MaxGap; x++)
        {
            var start = x;
            var ink = 0;
            var color = default(Rgb);
            for (; x < image.Width * 2; x++)
            {
                var column = Enumerable.Range(0, Height).Select(y => Pixel(x, y)).Where(c => c.Max >= 160).ToList();
                if (column.Count == 0)
                    break;
                ink += column.Count;
                color = column.Append(color).MaxBy(c => c.Max);
            }
            if (x == start)
                continue;
            // a filled circle, letters and other symbols have less ink
            if (x - start is < 12 or > 17 || ink < (x - start) * Height * 0.45)
                break;
            colors.Add(color);
            last = start;
            end = x;
        }
        if (colors.Count == 0)
            return null;
        return Value(colors, colors.Count > StarsPerColor ? ReadNumber(last, Pixel, image.Scale) : null);
    }

    /// <param name="colors">Color of each star</param>
    /// <param name="number">Number of master stars, null if it is not known</param>
    internal static string Value(List<Rgb> colors, int? number)
    {
        // five stars and a number for the master stars
        if (colors.Count > StarsPerColor)
            return number is { } master ? (StarsPerColor + master).ToString() : UnknownMasterStars;
        // on kuudra and fishing items the first stars change to pink for 6 to 10 and to aqua for 11 to 15
        var pink = colors.Count(c => c.Hue is > 270 and < 330);
        var aqua = colors.Count(c => c.Hue is > 160 and < 220);
        return (aqua > 0 ? 2 * StarsPerColor + aqua : pink > 0 ? StarsPerColor + pink : colors.Count).ToString();
    }

    /// <returns>1 to 5 or null if it is not clear, with the smallest gui scale there are not enough pixels</returns>
    private static int? ReadNumber(int left, Func<int, int, Rgb> pixel, double scale)
    {
        var pixels = (from y in Enumerable.Range(0, NumberSize) from x in Enumerable.Range(0, NumberSize) select (double)pixel(left + x, y).Max).ToArray();
        double darkest = pixels.Min(), range = Math.Max(1, pixels.Max() - darkest);
        var matches = Numbers.Select((shape, index) => (Number: index + 1,
                Error: string.Concat(shape.Split('\n').Select(r => r.TrimEnd('\r'))).Zip(pixels, (c, p) => Math.Abs((c == '#' ? 1 : 0) - (p - darkest) / range)).Average()))
            .OrderBy(m => m.Error).ToList();
        // the most similar ones differ in less than a tenth of the pixels
        return scale >= 1.9 && matches[0].Error < 0.15 && matches[0].Error < matches[1].Error * 0.7 ? matches[0].Number : null;
    }
}
