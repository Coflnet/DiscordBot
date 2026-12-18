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
        => filters.Where(f => !f.Key.EndsWith("GemType", StringComparison.Ordinal)).OrderByDescending(f => f.Key == "Color")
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
                return new($"{Title(TooltipFilters.ReforgeName(value))} reforge", 0);
            case "Rarity":
                return new(Title(value), null);
            case "HotPotatoCount":
                var books = long.Parse(value);
                return new($"{value} potato {(value == "1" ? "book" : "books")}",
                    Math.Min(books, 10) * Price("HOT_POTATO_BOOK") + Math.Max(0, books - 10) * Price("FUMING_POTATO_BOOK"));
            case "ArtOfTheWar":
                return new("The Art of War", Price("THE_ART_OF_WAR"));
            case "ArtOfPeace":
                return new("The Art of Peace", Price("THE_ART_OF_PEACE"));
            case "PowderCoating":
                return new("Divan's Powder Coating", Price("DIVAN_POWDER_COATING"));
            case "PlarvoidBook":
                return new($"{value} Polarvoid {(value == "1" ? "book" : "books")}", int.Parse(value) * Price("POLARVOID_BOOK"));
            case "FarmingForDummies":
                return new($"{value} Farming for Dummies", int.Parse(value) * Price("FARMING_FOR_DUMMIES"));
            case "JalapenoBook":
                return new("Jalapeno Book", Price("JALAPENO_BOOK"));
            case "StatsBook":
                return new("Book of Stats", Price("BOOK_OF_STATS"));
            case "Ethermerge":
                return new("Ether Transmission", Price("ETHERWARP_CONDUIT"));
            case "TunedTransmission":
                return new($"{value} Transmission {(value == "1" ? "Tuner" : "Tuners")}", int.Parse(value) * Price("TRANSMISSION_TUNER"));
            case "PowerAbilityScroll":
                return new(Title(value), Price(value));
            case "TalismanEnrichment":
                return new("Enriched", Price("TALISMAN_ENRICHMENT_MAGIC_FIND"));
            case "DyeItem":
                return value == "Any" ? new("Dyed", null) : new(Title(value.StartsWith("DYE_", StringComparison.Ordinal) ? value["DYE_".Length..] + " Dye" : value), Price(value));
            case "Skin" or "PetSkin":
                return value == "Any" ? new("Any skin", null) : new($"{Title(value)} skin", Price(filter == "PetSkin" ? "PET_SKIN_" + value : value));
            case "IsShiny":
                return new("Shiny", null);
            case "Candy":
                return new($"{value} pet candy used", null);
            case "Color":
                return new($"Color #{value}", null);
            case "CakeYear":
                return new($"Year {value}", null);
            case "HandlesFound":
                return new($"{value} {(value == "1" ? "handle" : "handles")} found", null);
            case "PartyHatColor" or "CrabHatColor":
                return new($"{Title(value)} hat", null);
            case "PartyHatYear":
                return new($"Hat from {value}", null);
            case "WinningBid":
                return new($"About {Number(value)} coins paid", null);
            case "EmanKills":
                return new($"About {Number(value)} enderman kills", null);
            case "SpiderKills":
                return new($"About {Number(value)} spider kills", null);
            case "ZombieKills":
                return new($"About {Number(value)} zombie kills", null);
            case "LogsCut":
                return new($"About {Number(value)} logs cut", null);
            case "CollectedCoins":
                return new($"About {Number(value)} coins consumed", null);
            case "BassWeight":
                return new($"About {Number(value)} lbs", null);
            // the level of the enchantment matters, hardly anyone pays for the exact number
            case "CompactBlocks":
                return new($"About {Number(value)} blocks for Compact", 0);
            case "ExpertiseKills":
                return new($"About {Number(value)} kills for Expertise", 0);
            case "IntelligenceBonus":
                return new($"{value} bonus intelligence", null);
            case "ManaDisintegrator":
                return new($"{value} Mana {(value == "1" ? "Disintegrator" : "Disintegrators")}", int.Parse(value) * Price("MANA_DISINTEGRATOR"));
            case "PartyHatEmoji":
                return new($"{Title(value)} hat", null);
            case "Model":
                return new($"{UpgradeReader.ModelName(value)} model", null);
            case "HelixSweep" or "HelixForagingFortune" or "HelixForagingWisdom" or "HelixHuntingWisdom":
                var booster = ItemData.SnakeCase(filter["Helix".Length..]).ToUpperInvariant() + "_BOOSTER";
                return new($"{Title(booster)} {value}", value == "2" ? Price(booster + "_UNCOMMON") : Math.Max(Price(booster), Price(booster + "_COMMON")));
            case "ThunderCharge":
                return new($"About {Number(value)} thunder charge", null);
            case "PickonimbusDurability":
                return new($"About {Number(value)} uses left", null);
            case "UnlockedSlotsMatch":
                return new($"Unlocked gem slots: {string.Join(", ", value.Split(',').Select(s => Title(Regex.Replace(s, @"_\d$", ""))))}", null);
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
        if (filter.StartsWith("DrillPart", StringComparison.Ordinal) || filter.StartsWith("Rod", StringComparison.Ordinal))
            return new(Title(value), Price(value.ToUpperInvariant()));
        if (UpgradeReader.IsRune(filter))
        {
            if (value == ">0")
                return new($"{UpgradeReader.RuneName(filter)} Rune (any level)", null);
            var rune = ItemData.RuneTag(filter);
            return new($"{UpgradeReader.RuneName(filter)} Rune {value}",
                prices.TryGetValue($"RUNE_{rune}_{value}", out var runePrice) ? runePrice : Price("UNIQUE_RUNE_" + rune));
        }
        if (filter.EndsWith("Gem", StringComparison.Ordinal))
        {
            // "amber0Gem" only accepts amber, "mining0Gem" has the type in an own filter
            var type = filters.GetValueOrDefault(filter + "Type") ?? Regex.Replace(filter, @"\d+Gem$", "").ToUpperInvariant();
            return new($"{Title(value)} {Title(type)} gem", Price($"{value}_{type}_GEM"));
        }
        return new($"{TooltipFilters.EnchantmentTitle(filter)} {value}", EnchantmentPrice(TooltipFilters.EnchantmentTag(filter), int.Parse(value), prices));
    }

    private static string Number(string range) => UpgradeReader.Middle(range).ToString("N0", CultureInfo.InvariantCulture);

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
