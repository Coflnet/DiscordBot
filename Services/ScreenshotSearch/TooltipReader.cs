using System.Text;

namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <summary>Finds and reads the text in a tooltip</summary>
internal static class TooltipReader
{
    /// <summary>Text in one color range without a larger gap. Columns are game pixels, <see cref="End"/> is exclusive.</summary>
    internal sealed record Run(string Text, int X, int End, int Y, int Height, int Glyphs, int Score)
    {
        /// <summary>Something that is no text directly before and after the run, like the scrambled characters around a recombobulated rarity</summary>
        internal bool Decorated { get; init; }
        /// <summary>Columns each character of the text covers, empty for spaces</summary>
        internal required IReadOnlyList<(int Start, int End)> Columns { get; init; }
        /// <summary>Color of each character, upgrades are only told apart by the color of the number</summary>
        internal IReadOnlyList<Rgb> Colors { get; init; } = [];
        /// <summary>Color of the symbol directly before the text, if there is one</summary>
        internal Rgb? Symbol { get; init; }
        internal bool HasSecondSymbol { get; init; }
    }

    internal sealed record Line(IReadOnlyList<Run> Runs)
    {
        internal int Y => Runs[0].Y;
        internal string Text { get; } = string.Join(' ', Runs.Select(r => r.Text));
        public override string ToString() => Text;
    }

    /// <summary>Space between two letters is one column, a space character adds four</summary>
    private const int SpaceGap = 3, MaxGap = 9;
    /// <summary>Stands for a single symbol or letter that is not known</summary>
    internal const char Unknown = '?';

    // Dark grey text is 85 and shadows are at most 63. Tags have a colored background which only leaves the text
    // with a higher limit, and the level of an enchantment can be white on a bright background.
    private static readonly Func<Rgb, bool>[] TextColors = [c => c.Max >= 76, c => c.Max >= 150, c => c.Min >= 170];

    internal static List<Line> Read(TooltipImage image, CancellationToken token = default)
    {
        var runs = new List<Run>();
        ReadAll(image, runs, token);
        var lines = SelectBest(runs, image);
        if (lines.SelectMany(l => l.Runs).Any(r => TooltipFilters.RarityOf(r) != null))
            return lines;
        // the rarity of recombobulated items can be shifted by a part of a game pixel
        ReadAll(image.Shifted(1 / 3d), runs, token);
        ReadAll(image.Shifted(2 / 3d), runs, token);
        return SelectBest(runs, image);
    }

    // The hex code is drawn in the color it describes. Dark dyes fall below every normal text threshold.
    // Accept the sampled RGB only if the hash and all six printed digits also match it.
    internal static string? ReadColorCode(TooltipImage image, Run label)
    {
        const int pitch = 6, height = 7, width = 7 * pitch - 1;
        var left = label.Columns["Color:".Length - 1].End + 5;
        if (left + width > image.Width || label.Y + height > image.Height)
            return null;
        Rgb Sample(int x, int y) => image.PixelAt(left + x + 0.5, label.Y + y + 0.5);
        var ink = (from x in Enumerable.Range(0, 5) from y in Enumerable.Range(0, height)
                   where x is 1 or 3 || y is 2 or 4 // strokes of the # glyph
                   select Sample(x, y))
            .GroupBy(c => c).MaxBy(g => g.Count())!.Key;
        var code = $"#{ink.R:X2}{ink.G:X2}{ink.B:X2}";
        Span<int> columns = stackalloc int[pitch - 1];
        for (var i = 0; i < code.Length; i++)
        {
            columns.Clear();
            for (var x = 0; x < columns.Length; x++)
                for (var y = 0; y < height; y++)
                {
                    var c = Sample(i * pitch + x, y);
                    if (Math.Abs(c.R - ink.R) + Math.Abs(c.G - ink.G) + Math.Abs(c.B - ink.B) < 12)
                        columns[x] |= 1 << y;
                }
            var (glyph, errors) = PixelFont.Default.Match(columns);
            if (glyph?.Char != code[i] || errors > 3)
                return null;
        }
        return code[1..];
    }

    private static void ReadAll(TooltipImage image, List<Run> runs, CancellationToken token)
    {
        var ink = new bool[image.Width, image.Height];
        var columns = new int[image.Width + 1];
        foreach (var isText in TextColors)
        {
            token.ThrowIfCancellationRequested();
            for (var y = 0; y < image.Height; y++)
                for (var x = 0; x < image.Width; x++)
                    ink[x, y] = isText(image[x, y]);
            foreach (var font in new[] { PixelFont.Default, PixelFont.SmallCapitals })
                for (var y = 0; y <= image.Height - font.Height; y++)
                {
                    token.ThrowIfCancellationRequested();
                    ReadRow(ink, columns, image.Width, y, font, runs);
                }
        }
    }

    private static List<Line> SelectBest(List<Run> runs, TooltipImage image)
    {
        // the same text is found with several limits and slightly shifted, the best reading wins
        var accepted = new List<Run>();
        foreach (var run in runs.Where(r => r.Glyphs > 1).OrderByDescending(r => r.Score))
            if (!accepted.Any(a => Overlaps(a, run)))
                accepted.Add(run);
        // a single letter is only trusted next to other text
        foreach (var run in runs.Where(r => r.Glyphs == 1).OrderByDescending(r => r.Score))
            if (!accepted.Any(a => Overlaps(a, run)) && accepted.Any(a => a.Y == run.Y && a.Height == run.Height))
                accepted.Add(run);

        return accepted.GroupBy(r => (r.Y, r.Height)).OrderBy(g => g.Key.Y)
            .Select(g => new Line(g.OrderBy(r => r.X).Select(r => AddColors(r, image)).ToList())).ToList();
    }

    private static Run AddColors(Run run, TooltipImage image)
    {
        Rgb Brightest(int from, int to) => Enumerable.Range(run.Y, run.Height - 1).SelectMany(y => Enumerable.Range(from, to - from).Select(x => image[x, y]))
            .DefaultIfEmpty().MaxBy(c => c.Max);
        bool IsEmpty(int x) => Brightest(x, x + 1).Max < 150;
        (int Start, int End)? SymbolBefore(int x)
        {
            var end = x;
            while (end > 0 && x - end < MaxGap && IsEmpty(end - 1))
                end--;
            var start = end;
            while (start > 0 && end - start <= MaxGap && !IsEmpty(start - 1))
                start--;
            // the side of a frame is thinner
            return end - start is > 2 and <= MaxGap ? (start, end) : null;
        }
        var symbol = SymbolBefore(run.X);
        return run with
        {
            Colors = run.Columns.Select(c => Brightest(c.Start, c.End)).ToList(),
            Symbol = symbol is { } found ? Brightest(found.Start, found.End) : null,
            HasSecondSymbol = symbol != null && SymbolBefore(symbol.Value.Start) != null
        };
    }

    private static bool Overlaps(Run a, Run b)
        => a.X < b.End && b.X < a.End && a.Y < b.Y + b.Height - 1 && b.Y < a.Y + a.Height - 1;

    private static void ReadRow(bool[,] ink, int[] columns, int width, int y, PixelFont font, List<Run> result)
    {
        Array.Clear(columns);
        for (var x = 0; x < width; x++)
            for (var row = 0; row < font.Height; row++)
                if (ink[x, y + row])
                    columns[x] |= 1 << row;

        var text = new StringBuilder();
        var positions = new List<(int Start, int End)>();
        int glyphs = 0, score = 0;
        void Finish()
        {
            while (text.Length > 0 && text[^1] is Unknown or ' ')
            {
                text.Length--;
                positions.RemoveAt(positions.Count - 1);
            }
            // corners of frames look like punctuation
            if (score > 0 && Enumerable.Range(0, text.Length).Any(i => char.IsLetterOrDigit(text[i]) || text[i] is '[' or ']'))
            {
                int start = positions[0].Start, end = positions[^1].End;
                result.Add(new(text.ToString(), start, end, y, font.Height, glyphs, score)
                {
                    Columns = positions.ToArray(),
                    Decorated = HasDecoration(start - 1, -1) && HasDecoration(end, 1)
                });
            }
            text.Clear();
            positions.Clear();
            glyphs = score = 0;
        }
        bool HasDecoration(int from, int direction)
        {
            var x = from;
            while (x >= 0 && x < width && columns[x] == 0)
                if (Math.Abs(x - from) > MaxGap)
                    return false;
                else
                    x += direction;
            if (x < 0 || x >= width)
                return false;
            // the side of a frame covers the whole height
            return columns[x] != (1 << font.Height) - 1;
        }

        for (var x = 0; x < width; x++)
        {
            if (columns[x] == 0)
                continue;
            var from = x;
            while (columns[x] != 0)
                x++;
            var (glyph, errors) = font.Match(columns.AsSpan(from, x - from));
            if (text.Length > 0 && from - positions[^1].End > MaxGap)
                Finish();
            var gap = text.Length > 0 ? from - positions[^1].End : 0;
            var isKnown = glyph != null && errors * 5 <= glyph.Ink;
            // tags in small capitals contain no symbols, it would be the frame between two of them
            if (!isKnown && (font == PixelFont.SmallCapitals || text.Length == 0 || text[^1] == Unknown || x - from > MaxGap))
            {
                Finish();
                continue;
            }
            if (gap >= SpaceGap)
            {
                text.Append(' ');
                positions.Add((from, from));
            }
            text.Append(isKnown ? glyph!.Char : Unknown);
            positions.Add((from, x));
            if (!isKnown)
                continue;
            glyphs++;
            score += glyph!.Ink - 4 * errors;
        }
        Finish();
    }
}
