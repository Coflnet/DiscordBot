using System.Text.Json;
using System.Text.RegularExpressions;

namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <summary>Builds the data the game has for an item, the price estimation needs it</summary>
internal static class ItemData
{
    private const string PetPrefix = "PET_";
    /// <summary>Old kuudra gear has these. The enchantments with the same name are the filters ending with "Enchant".</summary>
    private static readonly HashSet<string> Attributes =
    [
        "arachno", "arachno_resistance", "attack_speed", "blazing", "blazing_fortune", "blazing_resistance", "breeze", "combo", "deadeye", "dominance",
        "double_hook", "elite", "ender", "ender_resistance", "experience", "fisherman", "fishing_experience", "fishing_speed", "fortitude", "hunter",
        "ignition", "infection", "life_recovery", "life_regeneration", "lifeline", "magic_find", "mana_pool", "mana_regeneration", "mana_steal", "mending",
        "midas_touch", "speed", "trophy_hunter", "undead", "undead_resistance", "veteran", "vitality", "warrior"
    ];

    /// <summary>Names in the item data of filters that are a number or "yes"</summary>
    private static readonly Dictionary<string, string> Numbers = new()
    {
        ["Stars"] = "upgrade_level",
        ["HotPotatoCount"] = "hot_potato_count",
        ["ArtOfTheWar"] = "art_of_war_count",
        ["ArtOfPeace"] = "artOfPeaceApplied",
        ["PowderCoating"] = "divan_powder_coating",
        ["PlarvoidBook"] = "polarvoid",
        ["FarmingForDummies"] = "farming_for_dummies_count",
        ["Ethermerge"] = "ethermerge",
        ["TunedTransmission"] = "tuned_transmission",
        ["IsShiny"] = "is_shiny",
        ["JalapenoBook"] = "jalapeno_count",
        ["WinningBid"] = "winning_bid",
        ["EmanKills"] = "eman_kills",
        ["ThunderCharge"] = "thunder_charge",
        ["SpiderKills"] = "spider_kills",
        ["ZombieKills"] = "zombie_kills",
        ["LogsCut"] = "logs_cut",
        ["CollectedCoins"] = "collected_coins",
        ["BassWeight"] = "bass_weight",
        ["CompactBlocks"] = "compact_blocks",
        ["ExpertiseKills"] = "expertise_kills",
        ["ManaDisintegrator"] = "mana_disintegrator_count",
        ["PickonimbusDurability"] = "pickonimbus_durability",
        ["HandlesFound"] = "handles_found",
        ["CakeYear"] = "new_years_cake"
    };
    /// <summary>Names in the item data of filters that have the same text there</summary>
    private static readonly Dictionary<string, string> Texts = new()
    {
        ["Skin"] = "skin",
        ["DyeItem"] = "dye_item",
        ["PowerAbilityScroll"] = "power_ability_scroll",
        ["TalismanEnrichment"] = "talisman_enrichment",
        ["PartyHatColor"] = "party_hat_color",
        ["CrabHatColor"] = "party_hat_color",
        ["PartyHatEmoji"] = "party_hat_emoji",
        ["Model"] = "model"
    };

    /// <param name="tag">Internal id of the item</param>
    /// <param name="rarity">Rarity including upgrades</param>
    /// <param name="filters">What is known about it, as filters of the auction search</param>
    /// <param name="unlockedSlots">Names of the unlocked gemstone slots if they are known</param>
    /// <returns>Object in the format of an inventory slot</returns>
    internal static Dictionary<string, object> Create(string tag, string? rarity, IReadOnlyDictionary<string, string> filters, IReadOnlyList<string>? unlockedSlots = null)
    {
        var data = filters.TryGetValue("PetLevel", out var level) ? CreatePet(tag, rarity, int.Parse(level), filters) : CreateItem(tag, filters, unlockedSlots);
        return new()
        {
            ["count"] = 1,
            ["nbt"] = new Dictionary<string, object>
            {
                ["minecraft:custom_name"] = tag,
                ["minecraft:lore"] = new[] { rarity ?? "" },
                ["minecraft:custom_data"] = data
            }
        };
    }

    private static Dictionary<string, object> CreateItem(string tag, IReadOnlyDictionary<string, string> filters, IReadOnlyList<string>? unlockedSlots)
    {
        var data = new Dictionary<string, object> { ["id"] = tag };
        var enchantments = new Dictionary<string, int>();
        var attributes = new Dictionary<string, int>();
        var gems = new Dictionary<string, object>();
        if (unlockedSlots != null)
            // all slots count as unlocked without it, they did not have to be unlocked on old items
            data["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (unlockedSlots?.Count > 0)
            gems["unlocked_slots"] = unlockedSlots;
        foreach (var (filter, value) in filters)
            if (filter == "Reforge")
                data["modifier"] = value;
            else if (filter == "Recombobulated")
                data["rarity_upgrades"] = 1;
            else if (Numbers.TryGetValue(filter, out var number))
                data[number] = value == "yes" ? 1 : UpgradeReader.Middle(value);
            else if (Texts.TryGetValue(filter, out var text))
                data[text] = value;
            else if (filter.StartsWith("Rod", StringComparison.Ordinal))
                data[filter["Rod".Length..].ToLowerInvariant()] = new Dictionary<string, object> { ["part"] = value };
            else if (filter == "IntelligenceBonus")
                // every hour adds one
                data["bottle_of_jyrre_seconds"] = int.Parse(value) * 3600;
            else if (filter == "Color")
                data["color"] = string.Join(':', Convert.FromHexString(value));
            else if (UpgradeReader.IsRune(filter))
                data["runes"] = new Dictionary<string, int> { [RuneTag(filter)] = int.Parse(value) };
            else if (filter == "AbilityScroll")
                data["ability_scroll"] = value.Split(' ');
            else if (filter.StartsWith("DrillPart", StringComparison.Ordinal))
                data[SnakeCase(filter)] = value.ToLowerInvariant();
            else if (Regex.Match(filter, @"^([a-z]+)(\d)Gem(Type)?$") is { Success: true } gem)
                gems[$"{gem.Groups[1].Value.ToUpperInvariant()}_{gem.Groups[2].Value}{(gem.Groups[3].Success ? "_gem" : "")}"] = value;
            // there is no price for the item if one of these is an enchantment
            else if (Attributes.Contains(filter))
                attributes[filter] = int.Parse(value);
            else if (char.IsLower(filter[0]) || filter.EndsWith("Enchant", StringComparison.Ordinal))
                enchantments[SnakeCase(Regex.Replace(filter, "Enchant$", ""))] = int.Parse(value);
        if (enchantments.Count > 0)
            data["enchantments"] = enchantments;
        if (attributes.Count > 0)
            data["attributes"] = attributes;
        if (gems.Count > 0)
            data["gems"] = gems;
        return data;
    }

    private static Dictionary<string, object> CreatePet(string tag, string? rarity, int level, IReadOnlyDictionary<string, string> filters)
    {
        var pet = new Dictionary<string, object>
        {
            ["type"] = tag[PetPrefix.Length..],
            ["exp"] = PetExperience(level, rarity),
            ["tier"] = rarity ?? "",
            ["candyUsed"] = int.Parse(filters.GetValueOrDefault("Candy", "0"))
        };
        if (filters.TryGetValue("PetSkin", out var skin))
            pet["skin"] = skin;
        if (filters.TryGetValue("PetItem", out var item))
            pet["heldItem"] = item;
        return new() { ["id"] = "PET", ["petInfo"] = JsonSerializer.Serialize(pet) };
    }

    /// <summary>"GrandSearingRune" to "GRAND_SEARING"</summary>
    internal static string RuneTag(string filter) => filter switch
    {
        "EndRune" => "DRAGON",
        "BloodRune" => "BLOOD_2",
        "PestilenceRune" => "ZOMBIE_SLAYER",
        "FadingRainbowRune" => "AXE_RAINBOW",
        "BarkshatterRune" => "AXE_SHATTER",
        _ => UpgradeReader.RuneName(filter).Replace(' ', '_').ToUpperInvariant()
    };

    internal static string SnakeCase(string text) => Regex.Replace(text, "(?<=[a-z])(?=[A-Z])", "_").ToLowerInvariant();

    /// <summary>Experience needed for a level, rare pets start later in the list. Same as PetLevelFilter in SkyFilter.</summary>
    internal static long PetExperience(int level, string? rarity)
    {
        var start = rarity switch { "COMMON" => 0, "UNCOMMON" => 6, "RARE" => 11, "EPIC" => 16, _ => 20 };
        return Enumerable.Range(start, Math.Max(0, level - 1)).Sum(i => ExperiencePerLevel[Math.Min(i, ExperiencePerLevel.Length - 1)]);
    }

    // the dragons that go up to level 200 hatch at 100 and need the last value for all further levels
    private static readonly long[] ExperiencePerLevel =
    [
        100, 110, 120, 130, 145, 160, 175, 190, 210, 230, 250, 275, 300, 330, 360, 400, 440, 490, 540, 600,
        660, 730, 800, 880, 960, 1050, 1150, 1260, 1380, 1510, 1650, 1800, 1960, 2130, 2310, 2500, 2700, 2920, 3160, 3420,
        3700, 4000, 4350, 4750, 5200, 5700, 6300, 7000, 7800, 8700, 9700, 10800, 12000, 13300, 14700, 16200, 17800, 19500, 21300, 23200,
        25200, 27400, 29800, 32400, 35200, 38200, 41400, 44800, 48400, 52200, 56200, 60400, 64800, 69400, 74200, 79200, 84700, 90700, 97200, 104200,
        111700, 119700, 128200, 137200, 146700, 156700, 167700, 179700, 192700, 206700, 221700, 237700, 254700, 272700, 291700, 311700, 333700, 357700, 383700, 411700,
        441700, 476700, 516700, 561700, 611700, 666700, 726700, 791700, 861700, 936700, 1016700, 1101700, 1191700, 1286700, 1386700, 1496700, 1616700, 1746700, 1886700,
        0, 5555, 1886700
    ];
}
