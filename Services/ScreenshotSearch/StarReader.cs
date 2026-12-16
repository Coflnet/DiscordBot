namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <summary>Counts the upgrade stars behind the name of an item</summary>
internal static class StarReader
{
    private const int StarsPerColor = 5, MaxGap = 9;

    /// <returns>Value for the stars filter, null without stars</returns>
    internal static string? Read(TooltipReader.Run title, TooltipImage image)
    {
        var colors = new List<Rgb>();
        var end = title.End;
        for (var x = title.End; x < image.Width && x - end <= MaxGap; x++)
        {
            var start = x;
            var ink = 0;
            var color = default(Rgb);
            for (; x < image.Width; x++)
            {
                var column = Enumerable.Range(title.Y, Math.Min(title.Height, image.Height - title.Y)).Select(y => image[x, y]).Where(c => c.Max >= 150).ToList();
                if (column.Count == 0)
                    break;
                ink += column.Count;
                color = column.Append(color).MaxBy(c => c.Max);
            }
            if (x == start)
                continue;
            // a filled circle, letters and other symbols have less ink
            if (x - start is < 6 or > 9 || ink < (x - start) * title.Height / 2)
                break;
            colors.Add(color);
            end = x;
        }
        if (colors.Count == 0)
            return null;
        // five stars and a number for the master stars, the number is too small to tell apart
        if (colors.Count > StarsPerColor)
            return "6-10";
        // on kuudra and fishing items the first stars change to pink for 6 to 10 and to aqua for 11 to 15
        var pink = colors.Count(c => c.Hue is > 270 and < 330);
        var aqua = colors.Count(c => c.Hue is > 160 and < 220);
        return (aqua > 0 ? 2 * StarsPerColor + aqua : pink > 0 ? StarsPerColor + pink : colors.Count).ToString();
    }
}
