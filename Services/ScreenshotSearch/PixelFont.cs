namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <summary>
/// Letter shapes of the in-game text at one cell per game pixel. Small differences between resource packs are
/// covered by the tolerance of the matching, shapes that differ more are listed as additional variants.
/// </summary>
internal sealed class PixelFont
{
    internal sealed record Glyph(char Char, int[] Columns, int Ink);

    /// <summary>Rows of a line of text, including the row below the baseline if the font has one</summary>
    internal int Height { get; }
    private readonly ILookup<int, Glyph> byWidth;

    private PixelFont(int height, bool withBold, params string[] sheets)
    {
        Height = height;
        var glyphs = sheets.SelectMany(s => Parse(s, height)).ToList();
        if (withBold)
            glyphs.AddRange(glyphs.Select(Bold).ToList());
        byWidth = glyphs.ToLookup(g => g.Columns.Length);
    }

    internal (Glyph? Glyph, int Errors) Match(ReadOnlySpan<int> columns)
    {
        Glyph? best = null;
        var bestErrors = int.MaxValue;
        foreach (var glyph in byWidth[columns.Length])
        {
            var errors = 0;
            for (var i = 0; i < columns.Length; i++)
                errors += System.Numerics.BitOperations.PopCount((uint)(columns[i] ^ glyph.Columns[i]));
            if (errors >= bestErrors)
                continue;
            best = glyph;
            bestErrors = errors;
        }
        return (best, bestErrors);
    }

    // the game draws bold text twice, one pixel apart
    private static Glyph Bold(Glyph glyph)
    {
        var columns = new int[glyph.Columns.Length + 1];
        for (var i = 0; i < glyph.Columns.Length; i++)
        {
            columns[i] |= glyph.Columns[i];
            columns[i + 1] |= glyph.Columns[i];
        }
        return new(glyph.Char, columns, columns.Sum(c => System.Numerics.BitOperations.PopCount((uint)c)));
    }

    // first line: the characters, then the rows; characters are separated by an empty column
    private static IEnumerable<Glyph> Parse(string sheet, int height)
    {
        var lines = sheet.Replace("\r", "").Split('\n');
        var chars = lines[0].Where(c => c != ' ').ToArray();
        var rows = lines.Skip(1).Take(height).ToArray();
        var width = rows.Max(r => r.Length);
        var columns = Enumerable.Range(0, width + 1)
            .Select(x => Enumerable.Range(0, rows.Length).Sum(y => x < rows[y].Length && rows[y][x] == '#' ? 1 << y : 0)).ToArray();
        var index = 0;
        for (var x = 0; x < columns.Length; x++)
        {
            if (columns[x] == 0)
                continue;
            var start = x;
            while (columns[x] != 0)
                x++;
            var glyph = columns[start..x];
            yield return new(chars[index++], glyph, glyph.Sum(c => System.Numerics.BitOperations.PopCount((uint)c)));
        }
        if (index != chars.Length)
            throw new InvalidOperationException($"{chars.Length} characters but {index} shapes in the sheet starting with {chars[0]}");
    }

    internal static readonly PixelFont Default = new(8, true,
        """
        A B C D E F G H I J K L M
         ###  ####   ###  ####  ##### #####  #### #   # ###     # #   # #     #   #
        #   # #   # #   # #   # #     #     #     #   #  #      # #  #  #     ## ##
        ##### ####  #     #   # ###   ###   #  ## #####  #      # ###   #     # # #
        #   # #   # #     #   # #     #     #   # #   #  #      # #  #  #     #   #
        #   # #   # #     #   # #     #     #   # #   #  #      # #   # #     #   #
        #   # #   # #   # #   # #     #     #   # #   #  #  #   # #   # #     #   #
        #   # ####   ###  ####  ##### #      ###  #   # ###  ###  #   # ##### #   #

        """,
        """
        N O P Q R S T U V W X Y Z
        #   #  ###  ####   ###  ####   #### ##### #   # #   # #   # #   # #   # #####
        ##  # #   # #   # #   # #   # #       #   #   # #   # #   #  # #   # #      #
        # # # #   # ####  #   # ####   ###    #   #   # #   # #   #   #     #      #
        #  ## #   # #     #   # #   #     #   #   #   # #   # #   #  # #    #     #
        #   # #   # #     #   # #   #     #   #   #   #  # #  # # # #   #   #    #
        #   # #   # #     #  #  #   # #   #   #   #   #  # #  ## ## #   #   #   #
        #   #  ###  #      ## # #   #  ###    #    ###    #   #   # #   #   #   #####

        """,
        """
        a b c d e f g h i j k l m
              #               #         ##       #     #     # #    #
              #               #        #         #             #    #
         ###  # ##   ###   ## #  ###  ####  #### # ##  #     # #  # #  ## #
            # ##  # #   # #  ## #   #  #   #   # ##  # #     # # #  #  # # #
         #### #   # #     #   # #####  #   #   # #   # #     # ##   #  # # #
        #   # #   # #   # #   # #      #    #### #   # # #   # # #  #  #   #
         #### ####   ###   ####  ####  #       # #   # # #   # #  #  # #   #
                                           ####           ###
        """,
        """
        n o p q r s t u v w x y z
                                             #
                                             #
        ####   ###  # ##   ## # # ##   #### ### #   # #   # #   # #   # #   # #####
        #   # #   # ##  # #  ## ##  # #      #  #   # #   # #   #  # #  #   #    #
        #   # #   # #   # #   # #      ###   #  #   # #   # # # #   #   #   #   #
        #   # #   # ####   #### #         #  #  #   #  # #  # # #  # #   ####  #
        #   #  ###  #         # #     ####    #  ####   #    #### #   #     # #####
                    #         #                                         ####
        """,
        """
        0 1 2 3 4 5 6 7 8 9 + - /
         ###    #    ###   ###     ## #####   ##  #####  ###   ###                  #
        #   #  ##   #   # #   #   # # #      #    #   # #   # #   #   #            #
        #  ##   #       #     #  #  # ####  #         # #   # #   #   #            #
        # # #   #     ##    ##  #   #     # ####     #   ###   #### ##### #####   #
        ##  #   #    #        # #####     # #   #   #   #   #     #   #          #
        #   #   #   #   # #   #     # #   # #   #   #   #   #    #    #          #
         ###  ##### #####  ###      #  ###   ###    #    ###   ##               #

        """,
        """
        [ ] ( ) ' : . , V X E F j
        ### ###   ## ##   #       #   # #   # ##### #####   #
        #     #  #     #  #       #   #  ###  #     #
        #     # #       #   #     #   #  ###  #     #      ##
        #     # #       #         #   #  ###  ##### #####   #
        #     # #       #         ## ## #   # #     #       #
        #     #  #     #           ###  #   # #     #       #
        ### ###   ## ##     # # #   #   #   # ##### #       #
                                #                         ###
        """,
        """
        ( ) % ! #
          # #   #   # #  # #
         #   #  #  #  #  # #
        #     #    #  # #####
        #     #   #   #  # #
        #     #  #    # #####
         #   #   #  #    # #
          # #   #   # #  # #

        """,
        """
        R x A B C D G M P R S U W
        ####        ##### ####  ##### ##### ##### ##### ##### ####  ##### #   # #   #
        #  ##       #   # #  ## #     #   # #     # # # #   # #  ## #     #   # #   #
        ##### #   # #   # #  ## #     #   # #     # # # #   # #  ## #     #   # # # #
        #   #  ###  ##### ####  #     #   # #  ## # # # ##### ####  ##### #   # # # #
        #   #  ###  #   # #   # #     #   # #   # #   # #     #   #     # #   # # # #
        #   #  ###  #   # #   # #     #   # #   # #   # #     #   #     # #   # # # #
        #   # #   # #   # ##### ##### ##### ##### #   # #     #   # ##### ##### #####

        """,
        """
        a b c d e f g h i k l m n
              #               #        ###       #      #  #     #
              #               #        #         #         #     #
         #### ##### ##### ##### #####  #   ##### ##### ##  #  #  #  ##### #####
            # #   # #   # #   # #   # #### #   # #   #  #  # #   #  # # # #   #
        ##### #   # #     #   # #####  #   #   # #   #  #  ####  #  # # # #   #
        #   # #   # #   # #   # #      #   ##### #   #  #  #  ## #  # # # #   #
        ##### ##### ##### ##### #####  #       # #   # ### #  ## ## #   # #   #
                                           #####
        """,
        """
        o p r s t u w y 0 2 3 4 5
                                 #                     ##### ##### ##### #   # #####
                                 #                     #   # #   #     # #   # #
        ##### ##### ##### ##### #### #   # #   # #   # #  ##     #     # #   # #
        #   # #   # #   # #      #   #   # #   # #   # # # # #####  #### ##### #####
        #   # #   # #     #####  #   #   # # # # #   # ##  # #         #     #     #
        #   # ##### #         #  #   #   # # # # ##### #   # #         #     #     #
        ##### #     #     #####  ### ##### #####     # ##### ##### #####     # #####
              #                                  #####
        """,
        """
        6 7 8 9
        ##### ##### ##### #####
        #     #   # #   # #   #
        #         # #   # #   #
        #####     # ##### #####
        #   #    #  #   #     #
        #   #   #   #   #     #
        #####   #   ##### #####

        """);

    /// <summary>Five pixel high capitals the Iconographic mod uses for enchantments and tags</summary>
    internal static readonly PixelFont SmallCapitals = new(5, false,
        """
        A B C D E F G H I J K L M
         ###  ####   ###  ####  ##### #####  #### #   # ###     # #   # #     #   #
        #   # #   # #   # #   # #     #     #     #   #  #      # #  #  #     ## ##
        ##### ####  #     #   # ###   ###   #  ## #####  #      # ###   #     # # #
        #   # #   # #   # #   # #     #     #   # #   #  #  #   # #  #  #     #   #
        #   # ####   ###  ####  ##### #      ###  #   # ###  ###  #   # ##### #   #
        """,
        """
        N O P Q R S T U V W X Y Z
        #   #  ###  ####   ###  ####   #### ##### #   # #   # #   # #   # #   # #####
        ##  # #   # #   # #   # #   # #       #   #   # #   # #   #  # #   # #     #
        # # # #   # ####  #   # ####   ###    #   #   # #   # # # #   #     #     #
        #  ## #   # #     #  #  #   #     #   #   #   #  # #  ## ##  # #    #    #
        #   #  ###  #      ## # #   # ####    #    ###    #   #   # #   #   #   #####
        """);
}
