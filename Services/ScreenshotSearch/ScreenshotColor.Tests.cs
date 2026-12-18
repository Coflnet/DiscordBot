using NUnit.Framework;

namespace Coflnet.DiscordBot.ScreenshotSearch;

public class ScreenshotColorTests
{
    [TestCase("Color: #201c18", "201C18")]
    [TestCase("(GLITCHED - #17A8C4)", "17A8C4")]
    [TestCase("Color:", null)]
    [TestCase("Color: #201C1?", null)]
    [TestCase("Color: #17A8C44", null)]
    public void ReadsOnlyCompleteColorCodes(string line, string? expected)
    {
        var (seen, color) = UpgradeReader.ReadColor([new([new(line, 0, 0, 0, 8, 0, 0) { Columns = [] }])]);
        Assert.That(seen, Is.True);
        Assert.That(color, Is.EqualTo(expected));
    }

    [Test]
    public void ChecksDarkInkAgainstEveryPrintedHexDigit()
    {
        // #201C18 rendered on a dark tooltip, below the normal OCR threshold.
        string[] rows =
        [
            ".#.#. .###. .###. ..#.. .###. ..#.. .###.",
            ".#.#. #...# #...# .##.. #...# .##.. #...#",
            "##### ....# #..## ..#.. #.... ..#.. #...#",
            ".#.#. ..##. #.#.# ..#.. #.... ..#.. .###.",
            "##### .#... ##..# ..#.. #.... ..#.. #...#",
            ".#.#. #...# #...# ..#.. #...# ..#.. #...#",
            ".#.#. ##### .###. ##### .###. ##### .###."
        ];
        var label = new TooltipReader.Run("Color:", 0, 28, 0, 8, 6, 80) { Columns = [default, default, default, default, default, (27, 28)] };
        string? Read(byte blue)
        {
            var data = new byte[80 * 8 * 3];
            for (var y = 0; y < rows.Length; y++)
                for (var x = 0; x < rows[y].Length; x++)
                    if (rows[y][x] == '#')
                        new byte[] { 32, 28, blue }.CopyTo(data, (y * 80 + x + 33) * 3);
            return TooltipReader.ReadColorCode(TooltipImage.FromPixels(data, 80, 8), label);
        }
        Assert.That(Read(24), Is.EqualTo("201C18"));
        Assert.That(Read(25), Is.Null);
    }

    [Test]
    public void ColorIsKeptWhenOnlyOneValuableFilterCanBeShown()
    {
        var entries = FilterNames.Describe(new Dictionary<string, string>
        {
            ["Stars"] = "5",
            ["Color"] = "17A8C4",
        }, new Dictionary<string, long>());

        Assert.That(FilterNames.MostValuable(entries, 100_000, 1).Single().Text, Is.EqualTo("Color #17A8C4"));
    }

    [Test]
    public void ColoredItemLowballRequiresExactColorPricing()
    {
        const string plain = "Any  MYTHIC 1", colored = "Any [color, 23:168:196] MYTHIC 1";
        var exact = new PriceEstimate(50_000_000, 50_000_000, 5, colored, colored, colored);
        Assert.That(Lowball.Create(exact, new(), true, "17A8C4"), Is.Not.Null);
        Assert.That(Lowball.Create(exact with { LbinKey = plain }, new(), true, "17A8C4"), Is.Null);
        Assert.That(Lowball.Create(exact with { MedianKey = plain }, new(), true, "17A8C4"), Is.Null);
        Assert.That(Lowball.Create(exact with { ItemKey = plain, LbinKey = plain, MedianKey = plain }, new(), true, "17A8C4"), Is.Null);
    }
}
