using System.Globalization;
using System.Text.RegularExpressions;

namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <summary>Readable names of the filters and what they are worth</summary>
internal static class FilterNames
{
    /// <param name="Text">Like "Looting 6" or "2x Perfect Amber gem"</param>
    /// <param name="Value">Coins it adds to the item, null if that is not known</param>
    /// <param name="Filters">The filters it stands for</param>
    internal sealed record Entry(string Text, long? Value, IReadOnlyList<KeyValuePair<string, string>> Filters);

    /// <param name="filters">Filters of the auction search</param>
    /// <param name="prices">Price by item id, enchantments are "LOOTING_NEW;6"</param>
    internal static List<Entry> Describe(IReadOnlyDictionary<string, string> filters, IReadOnlyDictionary<string, long> prices)
        => filters.Where(f => !f.Key.EndsWith("GemType", StringComparison.Ordinal))
            .Select(f =>
            {
                var (text, value) = Describe(f.Key, f.Value, filters, prices);
                return new Entry(text, value, filters.Where(o => o.Key == f.Key || o.Key == f.Key + "Type").ToList());
            })
            .GroupBy(e => e.Text).Select(g => g.Count() == 1 ? g.First()
                : new Entry($"{g.Count()}x {g.Key}", g.Sum(e => e.Value), g.SelectMany(e => e.Filters).ToList())).ToList();

    /// <summary>The entries that matter most for the price, those without a known value like the stars are kept</summary>
    /// <param name="entries">All entries</param>
    /// <param name="minValue">Only entries worth more than this, what the enchanting table gives is worth nothing</param>
    /// <param name="count">How many at most</param>
    internal static List<Entry> MostValuable(List<Entry> entries, long minValue, int count)
        => entries.Where(e => e.Value is not { } value || value > minValue).OrderByDescending(e => e.Value ?? long.MaxValue).Take(count).ToList();

    private static (string Text, long? Value) Describe(string filter, string value, IReadOnlyDictionary<string, string> filters, IReadOnlyDictionary<string, long> prices)
    {
        // an item nobody sells is not worth much
        long Price(string tag) => prices.GetValueOrDefault(tag);
        switch (filter)
        {
            case "Reforge":
                // most only cost a few coins, the prices do not tell which ones need a reforge stone
                return new($"{Title(value)} reforge", 0);
            case "Rarity":
                return new(Title(value), null);
            case "PetLevel":
                return new($"Level {value}", null);
            case "Stars":
                return new($"{value} {(value == "1" ? "star" : "stars")}", null);
            case "UnlockedSlots":
                return new($"{value} unlocked gem {(value == "1" ? "slot" : "slots")}", null);
            case "Recombobulated":
                return new("Recombobulated", Price("RECOMBOBULATOR_3000"));
            case "AbilityScroll":
                var scrolls = value.Split(' ');
                return new(string.Join(", ", scrolls.Select(s => Title(s.Replace("_SCROLL", "")))) + (scrolls.Length == 1 ? " scroll" : " scrolls"), scrolls.Sum(Price));
            case "PetItem":
                return new($"Pet item: {Title(value.Replace("PET_ITEM_", ""))}", Price(value));
            case "PerfectGemsCount" or "FlawlessGemsCount":
                var quality = filter.Replace("GemsCount", "");
                return new($"{value} {quality.ToLowerInvariant()} {(value == "1" ? "gem" : "gems")}",
                    int.Parse(value) * Price($"{quality.ToUpperInvariant()}_RUBY_GEM"));
        }
        if (filter.StartsWith("DrillPart", StringComparison.Ordinal))
            return new(Title(value), Price(value));
        if (filter.EndsWith("Gem", StringComparison.Ordinal))
        {
            // "amber0Gem" only accepts amber, "mining0Gem" has the type in an own filter
            var type = filters.GetValueOrDefault(filter + "Type") ?? Regex.Replace(filter, @"\d+Gem$", "").ToUpperInvariant();
            return new($"{Title(value)} {Title(type)} gem", Price($"{value}_{type}_GEM"));
        }
        return new($"{TooltipFilters.EnchantmentTitle(filter)} {value}", EnchantmentPrice(TooltipFilters.EnchantmentTag(filter), int.Parse(value), prices));
    }

    private static long EnchantmentPrice(string tag, int level, IReadOnlyDictionary<string, long> prices)
    {
        // every level above 5 needs a Silex
        if (tag == "EFFICIENCY")
            return Math.Max(0, level - 5) * prices.GetValueOrDefault("SIL_EX");
        // enchantments that level up by using the item only have a price for the first level
        for (var lower = level; lower > 0; lower--)
            if (prices.TryGetValue($"{tag};{lower}", out var price))
                return price;
        return 0;
    }

    /// <summary>"AMBER_POLISHED_DRILL_ENGINE" to "Amber Polished Drill Engine"</summary>
    internal static string Title(string id) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(id.Replace('_', ' ').ToLowerInvariant())
        .Replace(" Of ", " of ").Replace(" The ", " the ");
}
