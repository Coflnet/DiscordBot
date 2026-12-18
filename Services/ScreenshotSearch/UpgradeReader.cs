using System.Globalization;
using System.Text.RegularExpressions;

namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <summary>Recognizes upgrades that have their own line or add a colored bonus to a stat</summary>
internal static class UpgradeReader
{
    private const string Yes = "yes", Any = "Any";
    private const int DefaultTeleportRange = 8, MostPotatoBooks = 15, DefaultManaCost = 50;
    private static readonly Regex Bonus = new(@"[(\[]\+([\d,.]+)[)\]]", RegexOptions.CultureInvariant);
    private static readonly Regex Rune = new(@"^(.+) Rune ([IVXl1]+)$", RegexOptions.CultureInvariant);
    private static readonly Regex ColorLine = new(@"^(?:Color\s*:|\(?GLITCHED\b)(?:\s*[-–—]?\s*#\s*([0-9A-F]{6})[\s)]*$)?",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private enum BonusColor { Other, Yellow, Gold, Red, Blue, Green }

    /// <param name="title">Name line of the tooltip</param>
    /// <param name="lines">All text</param>
    /// <param name="options">Filters available for the item and their values</param>
    /// <param name="filters">Where to add the found filters</param>
    internal static void Add(string title, IReadOnlyList<TooltipReader.Line> lines, IReadOnlyDictionary<string, List<string>> options,
        Dictionary<string, string> filters)
    {
        var runs = lines.SelectMany(l => l.Runs).ToList();
        void Set(string filter, string? value)
        {
            if (value != null && options.ContainsKey(filter))
                filters[filter] = value;
        }
        string? Find(string pattern) => runs.Select(r => Regex.Match(r.Text, pattern, RegexOptions.CultureInvariant)).FirstOrDefault(m => m.Success)?.Groups[1].Value;
        string? FindAround(string pattern) => Find(pattern) is { } text && ParseNumber(text) is { } number and > 0 ? Around(number) : null;
        bool Has(string text) => runs.Any(r => r.Text.Contains(text, StringComparison.Ordinal));

        AddStatBonuses(lines, Set);
        Set("Candy", Find(@"\((\d+)/10\) Pet Candy Used"));
        Set("TalismanEnrichment", Has("Enriched") ? Any : null);
        Set("IsShiny", runs.Any(r => r.Text.Contains(TooltipFilters.ShinyPrefix, StringComparison.Ordinal) && TooltipFilters.RarityOf(r) != null) ? Yes : null);
        Set("Ethermerge", Has("Ability: Ether Transmission") ? Yes : null);
        // only power orbs have this filter and none of them has this stat without the book
        Set("JalapenoBook", Has("Crit Chance") ? Yes : null);
        Set("TunedTransmission", ParseNumber(Find(@"Teleport (\d+) blocks")) is { } range and > DefaultTeleportRange ? (range - DefaultTeleportRange).ToString() : null);
        Set("StatsBook", Find(@"^Kills: ([\d,]+)$") == null ? null : ">0");
        Set("WinningBid", FindAround(@"Price paid: ([\d,]+) Coins"));
        Set("ThunderCharge", FindAround(@"^Charge: ([\d,]+)"));
        if (new[] { "EmanKills", "SpiderKills", "ZombieKills" }.FirstOrDefault(options.ContainsKey) is { } kills)
            // the Book of Stats shows kills too, but no armor with these upgrades can have it
            Set(kills, FindAround(options.ContainsKey("StatsBook") ? @"^Next Upgrade: .*\(([\d,]+)/" : @"^(?:Next Upgrade: .*\(|Kills: )([\d,]+)(?:/|$)"));
        Set("LogsCut", FindAround(@"^Logs Cut: ([\d,]+)$"));
        Set("CollectedCoins", FindAround(@"^Coins Consumed: ([\d,]+)$"));
        Set("BassWeight", FindAround(@"^Current weight: ([\d,]+) lbs"));
        Set("CompactBlocks", FindAround(@"^Compact [IVX]+ ([\d,]+)$"));
        Set("ExpertiseKills", FindAround(@"^Expertise [IVX]+ ([\d,]+)$"));
        Set("IntelligenceBonus", ParseNumber(Find(@"^Current Bonus: \+([\d,]+)"))?.ToString());
        // power orbs show it as a lower cost, all other items have the number behind it
        Set("ManaDisintegrator", Find(@"^Mana Cost: .*\((\d+)\W?\)") ?? (ParseNumber(Find(@"^Mana Cost: (\d+)% of max")) is { } cost and < DefaultManaCost ? (DefaultManaCost - cost).ToString() : null));
        Set("PickonimbusDurability", FindAround(@"(?:^|after )([\d,]+) uses"));
        Set("HandlesFound", Find(@"Handles obtained: ([1-9])/"));
        Set("CakeYear", Regex.Match(title, @"\(Year (\d+)\)") is { Success: true } year ? year.Groups[1].Value : null);
        if (new[] { "PartyHatColor", "CrabHatColor" }.FirstOrDefault(options.ContainsKey) is { } hat)
            Set(hat, options[hat].FirstOrDefault(c => c != Any && title.StartsWith(c + " ", StringComparison.OrdinalIgnoreCase)));
        if (options.TryGetValue("PartyHatEmoji", out var emojis))
            Set("PartyHatEmoji", emojis.FirstOrDefault(e => title.StartsWith(e + " ", StringComparison.OrdinalIgnoreCase)));
        if (options.TryGetValue("Model", out var models))
            Set("Model", TextMatch.Best(title.Replace(" Abicase", ""), models, ModelName));
        Set("PartyHatYear", Regex.Match(title, @"(\d+)(st|nd|rd|th) Anniversary") is { Success: true } hatYear ? (2019 + int.Parse(hatYear.Groups[1].Value)).ToString() : null);
        if (options.TryGetValue("DyeItem", out var dyes) && Find("^(.+) Dyed$") is { } dye)
            Set("DyeItem", TextMatch.Best(dye, dyes.Where(d => d.Contains("DYE")), d => Regex.Replace(d, "^DYE_|_DYE$", "")) ?? $"DYE_{dye.ToUpperInvariant().Replace(' ', '_')}");
        // the symbol in front looks like the letter o
        if (runs.Where(r => Regex.IsMatch(r.Text, @"^(\S )?Ability: ")).Select(r => r.Text.StartsWith("Ability", StringComparison.Ordinal) ? r.Symbol : r.Colors[0])
            .FirstOrDefault(c => c != null) is { } scroll && options.TryGetValue("PowerAbilityScroll", out var scrolls))
            Set("PowerAbilityScroll", scrolls.FirstOrDefault(s => s == GemReader.TypeOfSymbol(scroll) + "_POWER_SCROLL"));
        foreach (var rune in runs.Select(r => Rune.Match(r.Text)).Where(m => m.Success))
            if (TextMatch.Best(rune.Groups[1].Value, options.Keys.Where(IsRune), RuneName) is { } filter)
                Set(filter, rune.Groups[2].Value.Length.ToString());
    }

    internal static bool IsDyed(IReadOnlyList<TooltipReader.Line> lines) => lines.SelectMany(l => l.Runs).Any(r => r.Text.EndsWith(" Dyed", StringComparison.Ordinal));

    internal static (bool Seen, string? Hex) ReadColor(IReadOnlyList<TooltipReader.Line> lines, TooltipImage? image = null)
    {
        var matches = lines.SelectMany(l => l.Runs).Select(r => ColorLine.Match(r.Text)).Where(m => m.Success).ToList();
        var colors = matches.Where(m => m.Groups[1].Success).Select(m => m.Groups[1].Value.ToUpperInvariant()).Distinct().Take(2).ToList();
        if (colors.Count == 0 && image != null && matches.Count > 0)
            foreach (var run in lines.SelectMany(l => l.Runs).Where(r => r.Text.StartsWith("Color:", StringComparison.Ordinal) && r.Columns.Count >= 6))
                if (TooltipReader.ReadColorCode(image, run) is { } code)
                    return (true, code);
        return (matches.Count > 0, colors.Count == 1 ? colors[0] : null);
    }

    /// <summary>Name on the tooltip, some filters use a different one</summary>
    internal static string RuneName(string filter) => filter switch
    {
        "CoeursRune" => "Hearts",
        "GlaceRune" => "Ice",
        "NeveRune" => "Snow",
        _ => Regex.Replace(filter[..^"Rune".Length], "(?<=[a-z])(?=[A-Z])", " ")
    };

    /// <summary>Name of an Abicase on the tooltip</summary>
    internal static string ModelName(string model) => model switch
    {
        "SUMSUNG_1" => "Sumsung G3",
        "SUMSUNG_2" => "Sumsung GG",
        "BLUE_BLUE" => "Actually Blue",
        "BLUE_AQUA" => "Lighter Blue",
        _ => model.Replace("_", " but ")
    };

    internal static bool IsRune(string filter) => filter.Length > 4 && filter.EndsWith("Rune", StringComparison.Ordinal);

    private static void AddStatBonuses(IReadOnlyList<TooltipReader.Line> lines, Action<string, string?> set)
    {
        // "Health: +222 (+60) [+40] (+7)"
        var bonuses = (from line in lines
                       from run in line.Runs
                       // the mod has the name at the other side of the line
                       let stat = (run.Text.Contains(':') ? run : line.Runs[0]).Text.Split(':')[0]
                       where run.Colors.Count == run.Text.Length
                       from Match match in Bonus.Matches(run.Text)
                       let amount = ParseNumber(match.Groups[1].Value)
                       where amount != null
                       select (stat, color: ColorOf(run.Colors[match.Groups[1].Index]), isSquare: match.Value[0] == '[', amount: amount.Value)).ToList();
        long? Find(string stat, BonusColor color, bool isSquare)
            => bonuses.Where(b => b.stat == stat && b.color == color && b.isSquare == isSquare).Select(b => (long?)b.amount).FirstOrDefault();

        // every book adds 4 health and 2 defense or 2 damage and 2 strength
        var books = Find("Health", BonusColor.Yellow, false) / 4 ?? Find("Defense", BonusColor.Yellow, false) / 2
            ?? Find("Damage", BonusColor.Yellow, false) / 2 ?? Find("Strength", BonusColor.Yellow, false) / 2;
        // old items got twice as much from each book
        set("HotPotatoCount", books is > 0 ? (books > MostPotatoBooks ? books / 2 : books).ToString() : null);
        set("ArtOfTheWar", Find("Strength", BonusColor.Gold, true) == null ? null : Yes);
        set("ArtOfPeace", Find("Health", BonusColor.Red, true) == null ? null : Yes);
        set("PowderCoating", (Find("Mining Speed", BonusColor.Gold, true) ?? Find("Mining Fortune", BonusColor.Gold, true)) == null ? null : Yes);
        set("PlarvoidBook", (Find("Mining Speed", BonusColor.Blue, true) / 10)?.ToString());
        // the axe gets twice as much from a booster as the armor
        var isAxe = lines.SelectMany(l => l.Runs).Any(r => r.Text.StartsWith("Logs Cut: ", StringComparison.Ordinal));
        string? Booster(string stat, int better, int betterOfAxe)
            => Find(stat, BonusColor.Green, false) is { } amount ? amount == (isAxe ? betterOfAxe : better) ? "2" : "1" : null;
        set("HelixSweep", Booster("Sweep", 5, 10));
        set("HelixForagingFortune", Booster("Foraging Fortune", 10, 20));
        set("HelixForagingWisdom", Booster("Foraging Wisdom", 2, 3));
        set("HelixHuntingWisdom", Booster("Hunting Wisdom", 2, 3));
        set("FarmingForDummies", Find("Farming Fortune", BonusColor.Green, false)?.ToString());
    }

    private static BonusColor ColorOf(Rgb color) => color.Saturation < 0.27 ? BonusColor.Other : color.Hue switch
    {
        < 15 or >= 335 => BonusColor.Red,
        < 48 => BonusColor.Gold,
        < 75 => BonusColor.Yellow,
        > 100 and < 140 => BonusColor.Green,
        // the mod uses a lighter one
        > 200 and < 260 => BonusColor.Blue,
        _ => BonusColor.Other
    };

    private static long? ParseNumber(string? text)
        => decimal.TryParse(text?.Replace(",", ""), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? (long)number : null;

    /// <summary>Hardly any other item has exactly the same number</summary>
    private static string Around(long number) => $"{number * 9 / 10}-{number * 11 / 10}";

    /// <returns>The number on the tooltip</returns>
    internal static long Middle(string range) => (long)Math.Round(range.Split('-').Average(long.Parse), MidpointRounding.AwayFromZero);
}
