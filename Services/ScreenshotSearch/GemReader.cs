namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <param name="Quality">ROUGH, FLAWED, FINE, FLAWLESS or PERFECT</param>
/// <param name="Type">RUBY, JADE, ... or null if it could not be recognized</param>
internal sealed record Gem(string Quality, string? Type);

/// <summary>Recognizes the applied gemstones, empty and locked slots are skipped</summary>
internal static class GemReader
{
    internal const int IconSize = 16;
    internal static readonly string[] Types =
        ["RUBY", "AMETHYST", "JADE", "SAPPHIRE", "AMBER", "TOPAZ", "JASPER", "OPAL", "ONYX", "PERIDOT", "CITRINE", "AQUAMARINE"];
    private const double GreySaturation = 0.27;

    /// <param name="lines">The text of the image</param>
    /// <param name="image">The image</param>
    /// <param name="getIcon">Loads the 16x16 icon of a gem by quality and type, transparent pixels are null</param>
    internal static async Task<List<Gem>> Read(IReadOnlyList<TooltipReader.Line> lines, TooltipImage image,
        Func<string, string, Task<Rgb?[]?>> getIcon)
    {
        // the whole text in front of the slots, not the stat "Gemstone Fortune: +170 [+20]"
        foreach (var (line, index) in lines.Select((l, i) => (l, i)))
            foreach (var header in line.Runs.Where(r => TextMatch.Similarity(r.Text.Split(':', '[')[0], "Gemstones") > 0.85))
            {
                // the normal tooltip: "Gemstones: [x] [x]", continued on the next lines if there are many
                var gems = line.Runs.Where(r => r.X >= header.X)
                    .Concat(lines.Skip(index + 1).TakeWhile(l => l.Runs[0].Text.StartsWith('[')).SelectMany(l => l.Runs))
                    .SelectMany(r => ReadBrackets(r, image)).ToList();
                if (gems.Count == 0 && !header.Text.Contains('['))
                    gems = await ReadIcons(header, image, getIcon);
                if (gems.Count > 0)
                    return gems;
            }
        return [];
    }

    private static IEnumerable<Gem> ReadBrackets(TooltipReader.Run run, TooltipImage image)
    {
        for (var open = run.Text.IndexOf('['); open >= 0; open = run.Text.IndexOf('[', open + 1))
        {
            var close = run.Text.IndexOf(']', open);
            if (close < open + 2)
                continue;
            var quality = Quality(Brightest(image, run.Columns[open].Start, run.Columns[open].End, run.Y, run.Y + 7));
            // the bracket of an empty slot is grey
            if (quality != null)
                yield return new(quality, TypeOfSymbol(Brightest(image, run.Columns[open].End, run.Columns[close].Start, run.Y, run.Y + 7)));
        }
    }

    // The Iconographic mod centers one 26 pixel star per slot below the headline, 3 pixels apart. The star has the
    // color of the quality and the icon of the gem in its middle.
    private const int StarSize = 26, StarDistance = 29, MaxSlots = 6;

    private static async Task<List<Gem>> ReadIcons(TooltipReader.Run header, TooltipImage image, Func<string, string, Task<Rgb?[]?>> getIcon)
    {
        var gems = new List<Gem>();
        int top = header.Y + header.Height + 1, bottom = Math.Min(image.Height, top + StarSize + 8);
        var center = (header.X + header.End) / 2;
        int left = Math.Max(0, center - MaxSlots * StarDistance / 2), right = Math.Min(image.Width, center + MaxSlots * StarDistance / 2);
        if (bottom - top < StarSize || right <= left)
            return gems;

        var area = from y in Enumerable.Range(top, bottom - top) from x in Enumerable.Range(left, right - left) select (x, y);
        var background = area.GroupBy(p => image[p.x, p.y]).MaxBy(g => g.Count())!.Key;
        bool IsStar(int x, int y) => Difference(image[x, y], background) > 28;
        // below the stars follows a separator, they are the first block
        var firstRow = Enumerable.Range(top, bottom - top).FirstOrDefault(y => Enumerable.Range(left, right - left).Any(x => IsStar(x, y)), -1);
        if (firstRow < 0 || firstRow + StarSize - 2 > image.Height)
            return gems;
        var columns = Enumerable.Range(left, right - left).Where(x => Enumerable.Range(firstRow, StarSize - 2).Any(y => IsStar(x, y))).ToList();
        var count = (int)Math.Round((columns[^1] - columns[0] + 1 + StarDistance - StarSize) / (double)StarDistance);
        for (var slot = 0; slot < count; slot++)
        {
            int x = (columns[0] + columns[^1] + 1 - (count * StarDistance - (StarDistance - StarSize))) / 2 + slot * StarDistance, y = firstRow - 1;
            if (x < 0 || x + StarSize > image.Width || y + StarSize > image.Height)
                continue;
            var quality = Quality(Brightest(image, x, x + 4, y + 8, y + 18), isDimmed: true);
            if (quality == null)
                continue;
            string? bestType = null;
            var best = 0.45;
            foreach (var type in Types)
            {
                var icon = await getIcon(quality, type);
                if (icon == null)
                    continue;
                var difference = IconDifference(image, x + (StarSize - IconSize) / 2, y + (StarSize - IconSize) / 2, icon);
                if (difference < best)
                    (best, bestType) = (difference, type);
            }
            // an empty slot is as grey as the star of a rough gem, but has no icon in color
            if (bestType != null || quality != "ROUGH")
                gems.Add(new(quality, bestType));
        }
        return gems;
    }

    /// <returns>0 for the same icon, up to 1 for something entirely different</returns>
    internal static double IconDifference(TooltipImage image, int left, int top, Rgb?[] icon)
    {
        var best = 1d;
        for (var offsetY = -2; offsetY <= 2; offsetY++)
            for (var offsetX = -2; offsetX <= 2; offsetX++)
            {
                int x = left + offsetX, y = top + offsetY;
                if (x < 0 || y < 0 || x + IconSize > image.Width || y + IconSize > image.Height)
                    continue;
                // the area behind the icon has one color
                var background = Enumerable.Range(0, icon.Length).Where(i => icon[i] == null)
                    .Select(i => image[x + i % IconSize, y + i / IconSize]).GroupBy(c => c).MaxBy(g => g.Count())?.Key ?? default;
                double sum = 0, pixels = 0;
                for (var i = 0; i < icon.Length; i++)
                {
                    var actual = image[x + i % IconSize, y + i / IconSize];
                    var isFilled = Difference(actual, background) > 24;
                    if (icon[i] is not { } expected)
                    {
                        sum += isFilled ? 0.5 : 0;
                        pixels += isFilled ? 0.5 : 0;
                        continue;
                    }
                    pixels++;
                    sum += isFilled ? Math.Min(1, ColorDistance(actual, expected) / 220) : 1;
                }
                best = Math.Min(best, sum / pixels);
            }
        return best;
    }

    private static int Difference(Rgb a, Rgb b)
        => Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    private static double ColorDistance(Rgb a, Rgb b)
        => Math.Sqrt(Math.Pow(a.R - b.R, 2) + Math.Pow(a.G - b.G, 2) + Math.Pow(a.B - b.B, 2));

    private static Rgb Brightest(TooltipImage image, int fromX, int toX, int fromY, int toY)
    {
        var best = image[fromX, fromY];
        for (var y = fromY; y < toY; y++)
            for (var x = fromX; x < toX; x++)
                if (image[x, y].Max > best.Max)
                    best = image[x, y];
        return best;
    }

    /// <summary>The color of the rarity with the same rank: white, green, blue, purple or gold</summary>
    internal static string? Quality(Rgb color, bool isDimmed = false)
    {
        if (color.Saturation < GreySaturation)
            return isDimmed || color.Max >= 225 ? "ROUGH" : null;
        return color.Hue switch
        {
            >= 15 and < 60 => "PERFECT",
            >= 80 and < 165 => "FLAWED",
            >= 195 and < 250 => "FINE",
            >= 250 and < 330 => "FLAWLESS",
            _ => null
        };
    }

    /// <summary>The symbol in the slot has the chat color of the gem, the dark version of a color is a different gem</summary>
    internal static string? TypeOfSymbol(Rgb color)
    {
        var isBright = color.Max >= 215;
        if (color.Saturation < GreySaturation)
            return isBright ? "OPAL" : "ONYX";
        return color.Hue switch
        {
            < 15 or >= 335 => isBright ? "RUBY" : "CITRINE",
            < 48 => "AMBER",
            < 75 => "TOPAZ",
            < 165 => isBright ? "JADE" : "PERIDOT",
            < 250 => isBright ? "SAPPHIRE" : "AQUAMARINE",
            _ => isBright && color.Saturation < 0.75 ? "JASPER" : "AMETHYST"
        };
    }
}
