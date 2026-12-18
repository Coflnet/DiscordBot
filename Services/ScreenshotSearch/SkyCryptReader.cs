using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <summary>
/// Reads items on SkyCrypt. The website shows the same text as the game in a normal font with smooth edges, below a header
/// in the color of the rarity. The result has the positions and colors of the game, so everything else works the same.
/// </summary>
internal static class SkyCryptReader
{
    /// <param name="Lines">The name and all lines below it</param>
    /// <param name="Stars">Value for the stars filter, null without stars</param>
    internal sealed record Tooltip(List<TooltipReader.Line> Lines, string? Stars);

    private sealed record Word(string Text, List<Rgb> Colors, double Cost, int Start, int End);
    private sealed record State(int End, double Pen, double Cost, bool? IsBold, string Text, List<Rgb> Colors);

    /// <summary>A part of the image with text on one color</summary>
    /// <param name="Sides">First and last column of each row if the sides are round</param>
    private sealed record Area(Pixels Image, int Left, int Right, int Top, int Bottom, Rgb Background, Dictionary<int, (int Left, int Right)>? Sides = null)
    {
        internal int Ink(int x, int y)
            => x < Left || x >= Right || y < Top || y >= Bottom || Sides != null && (!Sides.TryGetValue(y, out var side) || x < side.Left || x >= side.Right)
                ? 0 : Difference(Image[x, y], Background);
    }

    private const int MinHeaderWidth = 200, MinInk = 30, HeaderTolerance = 14;
    /// <summary>In sizes of the font</summary>
    private const double LineHeight = 1.375, WordGap = 0.195;

    private static readonly Rgb[] Minecraft =
    [
        new(0, 0, 0), new(0, 0, 170), new(0, 170, 0), new(0, 170, 170), new(170, 0, 0), new(170, 0, 170), new(255, 170, 0), new(170, 170, 170),
        new(85, 85, 85), new(85, 85, 255), new(85, 255, 85), new(85, 255, 255), new(255, 85, 85), new(255, 85, 255), new(255, 255, 85), new(255, 255, 255)
    ];
    // the website has slightly different colors, and other ones in the header
    private static readonly Rgb[] TextColors =
    [
        new(111, 111, 111), new(52, 54, 254), new(0, 178, 0), new(29, 185, 172), new(183, 26, 27), new(234, 12, 234), new(254, 170, 1), new(183, 183, 183),
        new(152, 152, 152), new(117, 135, 243), new(93, 218, 93), new(93, 212, 234), new(252, 88, 88), new(255, 100, 224), new(244, 244, 104), new(255, 255, 255)
    ];
    private static readonly Rgb[] HeaderColors =
    [
        new(0, 0, 0), new(13, 41, 121), new(0, 170, 0), new(0, 140, 140), new(148, 3, 6), new(162, 0, 162), new(217, 144, 8), new(99, 99, 99),
        new(48, 48, 48), new(67, 67, 241), new(60, 188, 61), new(44, 173, 194), new(196, 63, 62), new(230, 104, 198), new(240, 199, 16), new(146, 146, 146)
    ];
    /// <summary>Index of the colors of all rarities</summary>
    private static readonly int[] Rarities = [4, 5, 6, 9, 10, 11, 12, 13, 15];

    /// <returns>null if it is not a screenshot of the website</returns>
    internal static Tooltip? Read(Pixels image, CancellationToken token = default)
    {
        if (FindHeader(image, token) is not { } header)
            return null;
        var body = FindBody(image, header.Left, header.Right, header.Bottom, header.Bottom - header.Top);
        var rows = FindRows(body);
        if (FindSize(rows) is not { } size || ReadTitle(image, header, body.Background, size, token) is not { } title)
            return null;

        var font = new SmoothFont(size, false);
        var lines = new List<TooltipReader.Line> { title.Line };
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var words = ReadLine(body, font, row.Top, row.Bottom);
            var (text, colors) = ToText(words, body.Background, TextColors);
            // a line that is too long continues in the next one: "(+25) (+10)" or the level of an enchantment
            if (lines.Count > 1 && Regex.IsMatch(text, @"^([(\[]|[IVX]+(,|$))"))
            {
                var last = lines[^1].Runs[0];
                lines[^1] = ToLine($"{last.Text} {text}", [.. last.Colors, default, .. colors], last.Y);
            }
            // a line has 10 pixels in the game
            else if (text.Any(char.IsLetterOrDigit))
                lines.Add(ToLine(text, colors, 20 + (int)Math.Round((row.BaseLine - rows[0].BaseLine) / (size * LineHeight)) * 10));
        }
        return new(lines, title.Stars);
    }

    private static TooltipReader.Line ToLine(string text, List<Rgb> colors, int y)
    {
        // symbols around the text are no part of it, like in the game
        static bool IsSymbol(char c) => c is TooltipReader.Unknown or ' ';
        var start = text.TakeWhile(IsSymbol).Count();
        var length = Math.Max(0, text.Length - start - text.Reverse().TakeWhile(IsSymbol).Count());
        var symbols = Enumerable.Range(0, start).Where(i => text[i] == TooltipReader.Unknown).ToList();
        return new([new(text.Substring(start, length), 8, 8 + length * 6, y, PixelFont.Default.Height, length, length * 10)
        {
            Columns = Enumerable.Range(0, length).Select(i => (8 + i * 6, 13 + i * 6)).ToList(),
            Colors = colors.Skip(start).Take(length).ToList(),
            Symbol = symbols.Count > 0 ? colors[symbols[^1]] : null,
            HasSecondSymbol = symbols.Count > 1
        }]);
    }

    private static int Difference(Rgb a, Rgb b) => Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    /// <summary>The widest area in the color of a rarity</summary>
    private static (int Left, int Right, int Top, int Bottom, int Color)? FindHeader(Pixels image, CancellationToken token)
    {
        (int Left, int Right, int Y, int Color) best = default;
        for (var y = 0; y < image.Height; y += 2)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x < image.Width; x++)
            {
                var pixel = image[x, y];
                var color = 0;
                foreach (var rarity in Rarities)
                    if (Difference(pixel, HeaderColors[rarity]) <= HeaderTolerance)
                    {
                        color = rarity;
                        break;
                    }
                if (color == 0)
                    continue;
                var left = x;
                while (x < image.Width && Difference(image[x, y], HeaderColors[color]) <= HeaderTolerance)
                    x++;
                if (x - left > best.Right - best.Left)
                    best = (left, x, y, color);
            }
        }
        if (best.Right - best.Left < Math.Max(MinHeaderWidth, image.Width / 4))
            return null;
        bool IsHeader(int y) => Enumerable.Range(best.Left + 3, 10).Any(x => Difference(image[x, y], HeaderColors[best.Color]) <= HeaderTolerance);
        int top = best.Y, bottom = best.Y;
        while (top > 0 && IsHeader(top - 1))
            top--;
        while (bottom < image.Height && IsHeader(bottom))
            bottom++;
        return (best.Left, best.Right, top, bottom, best.Color);
    }

    private static Area FindBody(Pixels image, int left, int right, int headerBottom, int headerHeight)
    {
        // there is a scroll bar at the right side
        var side = (right - left) / 33;
        var top = Math.Min(image.Height, headerBottom + 3 + headerHeight / 20);
        var background = (from y in Enumerable.Range(top, Math.Min(image.Height - top, headerHeight * 2))
                          where y % 3 == 0
                          from x in Enumerable.Range(left, right - left)
                          where x % 3 == 0
                          select image[x, y]).GroupBy(c => c).MaxBy(g => g.Count())?.Key ?? default;
        var bottom = top;
        while (bottom < image.Height && Difference(image[left + side, bottom], background) < MinInk)
            bottom++;
        return new(image, left + side, right - side, top, bottom, background);
    }

    /// <summary>Lines of text, there is always some space between them</summary>
    private static List<(int Top, int Bottom, int BaseLine)> FindRows(Area area)
    {
        var ink = Enumerable.Range(area.Top, area.Bottom - area.Top)
            .Select(y => Enumerable.Range(area.Left, area.Right - area.Left).Count(x => area.Ink(x, y) > MinInk)).Append(0).ToArray();
        var rows = new List<(int, int, int)>();
        for (var y = 0; y < ink.Length; y++)
        {
            var top = y;
            while (ink[y] > 0)
                y++;
            if (y - top > 5)
                // most letters end at the base line, the arms of a "T" are in the upper half
                rows.Add((area.Top + top, area.Top + y, area.Top + 1 + Enumerable.Range((top + y) / 2, (y - top + 1) / 2).MaxBy(r => ink[r] - ink[r + 1])));
        }
        return rows;
    }

    /// <summary>The size of the font from the distance between the lines</summary>
    private static double? FindSize(List<(int Top, int Bottom, int BaseLine)> rows)
    {
        if (rows.Count < 2)
            return null;
        // letters are half as high as a line
        var height = rows.Select(r => r.BaseLine - r.Top).Order().ElementAt(rows.Count / 2);
        var distances = rows.Zip(rows.Skip(1), (a, b) => b.BaseLine - a.BaseLine).ToList();
        var single = distances.Where(d => d > height * 1.4 && d < height * 2.4).Order().ToList();
        if (single.Count == 0)
            return null;
        double distance = single[single.Count / 2], lines = 0, total = 0;
        foreach (var d in distances)
        {
            var count = Math.Round(d / distance);
            if (count is < 1 or > 4 || Math.Abs(d / distance - count) > 0.12)
                continue;
            lines += count;
            total += d;
        }
        return total / lines / LineHeight;
    }

    private static (TooltipReader.Line Line, string? Stars)? ReadTitle(Pixels image, (int Left, int Right, int Top, int Bottom, int Color) header, Rgb background, double size, CancellationToken token)
    {
        // both the header and the dark box behind names with several colors have round sides
        Dictionary<int, (int Left, int Right)> FindSides(Rgb color, int tolerance, double minimum)
        {
            var found = new Dictionary<int, (int Left, int Right)>();
            for (var y = header.Top; y < header.Bottom; y++)
            {
                var columns = Enumerable.Range(header.Left, header.Right - header.Left).Where(x => Difference(image[x, y], color) <= tolerance).ToList();
                if (columns.Count > minimum)
                    found[y] = (columns[0], columns[^1] + 1);
            }
            return found;
        }
        var sides = FindSides(background, 8, size * 2);
        var hasBox = sides.Count > size;
        if (!hasBox)
            sides = FindSides(HeaderColors[header.Color], HeaderTolerance, size * 2);
        var area = new Area(image, sides.Values.Min(s => s.Left), sides.Values.Max(s => s.Right), sides.Keys.Min(), sides.Keys.Max() + 1,
            hasBox ? background : HeaderColors[header.Color], sides);
        if (!hasBox)
        {
            // the icon is at the left side with some space to the name
            var columns = Enumerable.Range(area.Left, area.Right - area.Left)
                .Where(x => Enumerable.Range(area.Top, area.Bottom - area.Top).Any(y => area.Ink(x, y) > MinInk)).ToList();
            var gap = Enumerable.Range(1, Math.Max(0, columns.Count - 1)).LastOrDefault(i => columns[i] - columns[i - 1] > size * 1.2);
            if (columns.Count > 0)
                area = area with { Left = Math.Max(area.Left, columns[gap] - 2) };
        }

        var rows = FindRows(area);
        if (rows.Count is 0 or > 4)
            return null;
        // the name is larger than the text on wide screens
        (SmoothFont Font, List<List<Word>> Lines, int Letters)? best = null;
        foreach (var factor in new[] { 1, 18 / 14d, 18 / 16d })
        {
            token.ThrowIfCancellationRequested();
            var candidate = new SmoothFont(size * factor, true);
            var read = rows.Select(r => ReadLine(area, candidate, r.Top, r.Bottom)).ToList();
            var all = string.Concat(read.SelectMany(l => l).Select(w => w.Text));
            // with the wrong size only parts of letters look like an "I"
            var letters = all.Count(c => c is not TooltipReader.Unknown and not 'I');
            if (best == null || letters > best.Value.Letters)
                best = (candidate, read, letters);
            if (letters > all.Length * 0.8)
                break;
        }
        var (font, lines, _) = best!.Value;
        var stars = new List<Rgb>();
        int? number = null;
        var words = new List<Word>();
        foreach (var (row, line) in rows.Zip(lines))
            foreach (var word in line)
                if (words.Count > 0 && ReadStars(area, font, row.Top, row.Bottom, word) is { } found)
                {
                    // without other colors they are white like the name
                    stars.AddRange(hasBox ? found.Colors : found.Colors.Select(_ => Minecraft[6]));
                    number = found.Number;
                }
                // "DR-X655" has a lot of space behind the dash
                else if (words.Count > 0 && words[^1].Text.EndsWith('-'))
                    words[^1] = words[^1] with { Text = words[^1].Text + word.Text, Colors = [.. words[^1].Colors, .. word.Colors] };
                else
                    words.Add(word);
        var (text, colors) = ToText(words, area.Background, HeaderColors);
        // without other colors the name is white and only the header has the color
        var title = ToLine(CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text.ToLowerInvariant()),
            hasBox ? colors : text.Select(_ => Minecraft[header.Color]).ToList(), 0);
        return title.Text.Length == 0 ? null : (title, stars.Count == 0 ? null : StarReader.Value(stars, number));
    }

    /// <summary>The stars are filled circles without space between them, the last one can have the number of master stars</summary>
    private static (List<Rgb> Colors, int? Number)? ReadStars(Area area, SmoothFont font, int top, int bottom, Word word)
    {
        var inWord = Enumerable.Range(word.Start, word.End - word.Start);
        // compressed images have some color around the circles
        var edge = Enumerable.Range(top, bottom - top).Max(y => inWord.Max(x => area.Ink(x, y))) * 0.4;
        var rows = Enumerable.Range(top, bottom - top).Where(y => inWord.Any(x => area.Ink(x, y) > edge)).ToList();
        var columns = inWord.Where(x => rows.Any(y => area.Ink(x, y) > edge)).ToList();
        int left = columns[0], right = columns[^1] + 1, height = rows[^1] + 1 - rows[0], width = right - left;
        var ink = rows.Sum(y => columns.Count(x => area.Ink(x, y) > edge));
        // higher and with more ink than letters, some phones show smaller ones that look like a filled O
        if (width < height * 0.8 || ink < height * width * 0.5 || height < font.Size * 0.84 && !Regex.IsMatch(word.Text, "^[O0QCG@?]{2,}.?$|^.$"))
            return null;
        var count = (int)Math.Max(1, Math.Round(width / (height * 1.04)));
        var size = (double)width / count;
        var colors = Enumerable.Range(0, count).Select(i =>
        {
            var pixels = from y in rows from x in Enumerable.Range(left + (int)(i * size), (int)size) select (Ink: area.Ink(x, y), Color: area.Image[x, y]);
            return ToMinecraft(pixels.MaxBy(p => p.Ink).Color, area.Background, HeaderColors);
        }).ToList();
        return (colors, count > 5 ? ReadNumber(area, font, right - height, rows[0], height) : null);
    }

    /// <summary>Reads the number that is cut out of a filled circle</summary>
    /// <returns>1 to 5 or null if it is not clear</returns>
    private static int? ReadNumber(Area area, SmoothFont font, int left, int top, int size)
    {
        // without the border of the circle
        var points = (from y in Enumerable.Range(0, 24) from x in Enumerable.Range(0, 24)
                      let point = (X: (x + 0.5) / 24 - 0.5, Y: (y + 0.5) / 24 - 0.5)
                      where point.X * point.X + point.Y * point.Y < 0.15
                      select point).ToList();
        // the symbols of the website, bold text has thicker circles and so thinner numbers. Some phones show other ones with normal digits
        var known = StarReader.Numbers.SelectMany((number, i) =>
        {
            var rows = number.Split('\n');
            bool IsHole(double x, double y) => rows[(int)((y + 0.5) * StarReader.NumberSize)][(int)((x + 0.5) * StarReader.NumberSize)] == '.';
            return new[] { 0, 0.02, 0.03 }.Select(d => (Number: i + 1, Shape: points.Select(p =>
                IsHole(p.X - d, p.Y - d) && IsHole(p.X + d, p.Y - d) && IsHole(p.X - d, p.Y + d) && IsHole(p.X + d, p.Y + d) ? 1d : 0).ToArray()));
        }).Concat(from glyph in font.Glyphs[0]
                  where glyph.Char is >= '1' and <= '5'
                  let digitHeight = glyph.Alpha.Length / glyph.Width
                  let inkRows = Enumerable.Range(0, digitHeight).Where(y => glyph.Alpha.Skip(y * glyph.Width).Take(glyph.Width).Any(a => a > 0.5f)).ToList()
                  from part in new[] { 0.46, 0.54, 0.62 }
                  let scale = inkRows.Count / part
                  select (Number: glyph.Char - '0', Shape: points.Select(p =>
                  {
                      int x = (int)Math.Floor(p.X * scale + glyph.Width / 2d), y = (int)Math.Floor(p.Y * scale + (inkRows[0] + inkRows[^1] + 1) / 2d);
                      return x >= 0 && x < glyph.Width && y >= 0 && y < digitHeight ? (double)glyph.Alpha[y * glyph.Width + x] : 0;
                  }).ToArray()));
        var shapes = known.ToList();
        // the circle can be a few pixels next to the expected position
        var matches = (from x in new[] { -0.08, -0.04, 0, 0.04, 0.08 } from y in new[] { -0.05, 0, 0.05 }
                       let found = points.Select(p => -(double)area.Ink((int)(left + (p.X + 0.5 + x) * size), (int)(top + (p.Y + 0.5 + y) * size))).ToArray()
                       from shape in shapes
                       select (shape.Number, Similarity: Correlation(found, shape.Shape)))
            .GroupBy(m => m.Number).Select(g => (Number: g.Key, Similarity: g.Max(m => m.Similarity))).OrderByDescending(m => m.Similarity).ToList();
        return matches[0].Similarity > 0.6 && matches[0].Similarity - matches[1].Similarity > 0.05 ? matches[0].Number : null;
    }

    private static double Correlation(double[] first, double[] second)
    {
        double a = first.Average(), b = second.Average();
        double Sum(Func<double, double, double> part) => first.Zip(second, (x, y) => part(x - a, y - b)).Sum();
        return Sum((x, y) => x * y) / Math.Sqrt(Math.Max(1e-9, Sum((x, _) => x * x) * Sum((_, y) => y * y)));
    }

    private static (string Text, List<Rgb> Colors) ToText(List<Word> words, Rgb background, Rgb[] palette)
        => (string.Join(' ', words.Select(w => w.Text)),
            words.SelectMany(w => w.Colors.Select(c => ToMinecraft(c, background, palette)).Prepend(default)).Skip(1).ToList());

    /// <summary>Small letters never cover a whole pixel, so the color is somewhere between the background and the real one</summary>
    private static Rgb ToMinecraft(Rgb color, Rgb background, Rgb[] palette)
    {
        double[] Vector(Rgb c) => [c.R - background.R, c.G - background.G, c.B - background.B];
        var read = Vector(color);
        return Minecraft[Enumerable.Range(0, palette.Length).MinBy(i =>
        {
            var known = Vector(palette[i]);
            var length = known.Sum(v => v * v);
            var part = length == 0 ? 0 : Math.Clamp(read.Zip(known, (a, b) => a * b).Sum() / length, 0, 1);
            return Math.Sqrt(read.Zip(known, (a, b) => Math.Pow(a - part * b, 2)).Sum()) + 0.35 * (1 - part) * Math.Sqrt(length);
        })];
    }

    private static List<Word> ReadLine(Area area, SmoothFont font, int top, int bottom)
    {
        var words = new List<(int Start, int End)>();
        foreach (var x in Enumerable.Range(area.Left, area.Right - area.Left).Where(x => Enumerable.Range(top, bottom - top).Any(y => area.Ink(x, y) > MinInk)))
            if (words.Count > 0 && x - words[^1].End < font.Size * WordGap)
                words[^1] = (words[^1].Start, x + 1);
            else
                words.Add((x, x + 1));
        // the bottom of most letters. Symbols can end somewhere else, so the rows next to it are tried too. The longest "word" can be the stars
        var longest = words.OrderByDescending(s => s.End - s.Start).Take(2).ToList();
        var baseLine = longest.Select(word =>
        {
            var ink = Enumerable.Range(top, bottom - top).Select(y => Enumerable.Range(word.Start, word.End - word.Start).Count(x => area.Ink(x, y) > MinInk)).Append(0).ToArray();
            return top + 1 + Enumerable.Range((bottom - top) / 2, (bottom - top + 1) / 2).MaxBy(y => ink[y] - ink[y + 1]);
        }).SelectMany(drop => new[] { drop, drop - 1, drop + 1 }).Distinct().MinBy(b => longest.Sum(s => ReadWord(area, font, b, s.Start, s.End).Cost));
        return words.Select(s => ReadWord(area, font, baseLine, s.Start, s.End)).ToList();
    }

    /// <summary>Finds the letters that look the most like the word, each one can only start where the one before it ended</summary>
    private static Word ReadWord(Area area, SmoothFont font, int baseLine, int start, int end)
    {
        const int margin = 3, beam = 4;
        int width = end - start + 2 * margin, height = font.Height, top = baseLine - font.Ascent, left = start - margin;
        var ink = new float[width * height];
        float[] columns = new float[width], sums = new float[width];
        for (var y = 0; y < height; y++)
            for (var x = margin; x < width - margin; x++)
            {
                columns[x] = Math.Max(columns[x], ink[y * width + x] = area.Ink(left + x, top + y));
                sums[x] += ink[y * width + x];
            }
        // compressed images have some color around the letters
        var blank = Math.Max(MinInk, 0.16 * columns.Max());
        bool IsBlank(int x) => columns[x] <= blank;
        // otherwise many small letters could fit better than a large one
        var letterCost = 0.012 * font.Size * font.Size;

        var states = new List<State>?[width + 1];
        void Add(State state)
        {
            var list = states[state.End] ??= [];
            var same = list.FindIndex(s => s.Text[^1] == state.Text[^1] && s.IsBold == state.IsBold && !(Math.Abs(s.Pen - state.Pen) >= 0.6));
            if (same < 0)
                list.Add(state);
            else if (state.Cost < list[same].Cost)
                list[same] = state;
        }

        // the part of the ink that is different, null if it is another letter
        (State State, double Error)? Place(State from, SmoothFont.Glyph glyph, double pen, double distance, int shapeEnd)
        {
            int first = (int)Math.Floor(pen) + glyph.Left, last = first + glyph.Width;
            if (first < 0 || last > width || last <= from.End)
                return null;
            // most letters are already different in the sums of their columns, which is a lot faster
            float sum = 0, difference = 0;
            for (var x = 0; x < glyph.Width; x++)
                sum += sums[first + x];
            for (var x = 0; x < glyph.Width; x++)
                difference += Math.Abs(sums[first + x] * glyph.Ink / Math.Max(1, sum) - glyph.Columns[x]);
            if (difference > 0.5f * glyph.Ink)
                return null;
            // a soft edge next to the letter is no other one
            var until = last < shapeEnd && last >= shapeEnd - Math.Max(1.5, font.Size * 0.05) ? shapeEnd : last;
            float product = 0, squares = 0, brightest = 0;
            for (var y = 0; y < height; y++)
                for (var x = 0; x < glyph.Width; x++)
                {
                    float alpha = glyph.Alpha[y * glyph.Width + x], value = ink[y * width + first + x];
                    product += alpha * value;
                    squares += alpha * alpha;
                    if (alpha > 0.5f)
                        brightest = Math.Max(brightest, value);
                }
            // how bright the letter would be without smooth edges
            var full = product / squares;
            if (full < MinInk || brightest < MinInk)
                return null;
            // edges count more for dots than for letters
            float tolerance = (float)font.Size * 0.12f, limit = 0.5f * glyph.Ink + tolerance, error = 0;
            for (var y = 0; y < height; y++)
            {
                for (var x = from.End; x < until; x++)
                    error += Math.Abs(Math.Min(1.2f, ink[y * width + x] / full) - (x < first || x >= last ? 0 : glyph.Alpha[y * glyph.Width + x - first]));
                if (error > limit)
                    return null;
            }
            // from all pixels, the edges have other colors on some screens
            byte Channel(Func<Rgb, byte> channel)
            {
                float sum = 0, background = channel(area.Background);
                for (var i = 0; i < glyph.Alpha.Length; i++)
                    // the last line can be cut off
                    if (glyph.Alpha[i] > 0 && ink[i / glyph.Width * width + first + i % glyph.Width] > 0)
                        sum += glyph.Alpha[i] * (channel(area.Image[left + first + i % glyph.Width, top + i / glyph.Width]) - background);
                return (byte)Math.Clamp(background + sum / squares, 0, 255);
            }
            var color = new Rgb(Channel(c => c.R), Channel(c => c.G), Channel(c => c.B));
            return (new(until, pen + glyph.Advance, from.Cost + error + letterCost + 0.05 * Math.Abs(distance) * font.Size * font.Size,
                glyph.IsBold, from.Text + glyph.Char, [.. from.Colors, color]), Math.Max(0, error - tolerance) / glyph.Ink);
        }

        State? best = null;
        for (var at = 0; at <= width; at++)
        {
            var current = at == 0 ? [new State(0, double.NaN, 0, null, "", [])] : states[at]?.OrderBy(s => s.Cost).Take(beam).ToList();
            if (current == null)
                continue;
            var next = at;
            while (next < width && IsBlank(next))
                next++;
            var shapeEnd = next;
            while (shapeEnd < width && !IsBlank(shapeEnd))
                shapeEnd++;
            foreach (var state in current.Where(s => best == null || s.Cost < best.Cost))
            {
                if (next == width)
                {
                    best = state;
                    break;
                }
                var glyphs = from phase in Enumerable.Range(0, SmoothFont.Phases)
                             from glyph in font.Glyphs[phase]
                             where (state.IsBold == null || state.IsBold == glyph.IsBold) && glyph.Width <= shapeEnd - next + 2
                             select (Glyph: glyph, Part: (double)phase / SmoothFont.Phases);
                var isFree = double.IsNaN(state.Pen);
                // without a gap the letters touch each other
                if (!isFree && next == at)
                {
                    foreach (var (glyph, part) in glyphs)
                        for (var kerning = 0.02; kerning >= -0.12; kerning -= 0.02)
                        {
                            var pen = state.Pen + kerning * font.Size;
                            if ((int)((pen - Math.Floor(pen)) * SmoothFont.Phases) == (int)(part * SmoothFont.Phases) && Place(state, glyph, Math.Floor(pen) + part, kerning, shapeEnd) is { } placed)
                                Add(placed.State);
                        }
                    AddSymbol();
                    continue;
                }
                var found = new List<(State State, double Error)>();
                // only shapes that do not look like one letter can be several ones
                foreach (var isWhole in new[] { true, false })
                {
                    if (found.Any(f => f.Error < 0.15))
                        break;
                    found.AddRange(from g in glyphs
                                   where g.Glyph.Width >= shapeEnd - next - 2 == isWhole
                                   let edge = next - g.Glyph.Left + g.Part
                                   // the lower part of a "j" is below the letter before it
                                   let expected = Math.Floor(state.Pen) + g.Part
                                   from pen in !isFree && expected + g.Glyph.Left < at ? [edge - 1, edge, edge + 1, expected - 1, expected, expected + 1] : new[] { edge - 1, edge, edge + 1 }
                                   let distance = isFree ? 0 : (pen - state.Pen) / font.Size
                                   where distance is > -0.13 and < 0.07
                                   let placed = Place(state, g.Glyph, pen, distance, shapeEnd)
                                   where placed != null
                                   select placed.Value);
                }
                foreach (var (placed, _) in found)
                    Add(placed);
                if (found.Any(f => f.State.End >= shapeEnd && f.Error < 0.15))
                    continue;
                AddSymbol();

                void AddSymbol()
                {
                    // the symbol of a gem can touch the bracket behind it
                    var bracket = font.Glyphs[0].First(g => g.Char == ']');
                    if (state.Text == "[" && shapeEnd - next > bracket.Width + font.Size * 0.3 && Enumerable.Range(shapeEnd, width - shapeEnd).All(IsBlank))
                    {
                        var symbol = Symbol(shapeEnd - bracket.Width);
                        Add(new(shapeEnd, double.NaN, symbol.Cost + letterCost, null, symbol.Text + ']', [.. symbol.Colors, state.Colors[0]]));
                        return;
                    }
                    Add(Symbol(shapeEnd));
                }

                State Symbol(int symbolEnd)
                {
                    float strongest = 0, middle = 0, total = 0;
                    var middleAt = 0;
                    // the sides can be a part of the bracket around it
                    var side = (symbolEnd - next) / 4;
                    for (var x = next; x < symbolEnd; x++)
                        for (var y = 0; y < height; y++)
                        {
                            var value = ink[y * width + x];
                            total += value;
                            strongest = Math.Max(strongest, value);
                            if (value > middle && x >= next + side && x < symbolEnd - side)
                                (middle, middleAt) = (value, y * width + x);
                        }
                    var cost = state.Cost + 0.45 * total / strongest + 2 * letterCost;
                    return state.Text.EndsWith(TooltipReader.Unknown) ? state with { End = symbolEnd, Cost = cost }
                        : new(symbolEnd, double.NaN, cost, null, state.Text + TooltipReader.Unknown,
                            [.. state.Colors, area.Image[left + middleAt % width, top + middleAt / width]]);
                }
            }
        }
        return new(FixLetters(best!.Text), best.Colors, best.Cost, start, end);
    }

    /// <summary>A large i and a small L only differ in their height</summary>
    private static string FixLetters(string word)
    {
        if (Regex.IsMatch(word, "^[lIVX]+[,.]?$"))
            return word.Replace('l', 'I');
        word = Regex.Replace(word, @"^\|(?=\?\]$)", "[");
        // a symbol next to the text can have a part that looks like a letter
        if (Regex.IsMatch(word, @"^[A-Za-z0-9]\?$|^\?[A-Za-z0-9]$"))
            return new(TooltipReader.Unknown, 2);
        word = Regex.Replace(word, "(?<=[a-z])I", "l");
        // "Impaling" or "Infinite", but not "lbs"
        return Regex.Replace(word, "^l(?=[c-z-[eilou]])", "I");
    }
}
