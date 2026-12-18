using System.Text.RegularExpressions;

namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <param name="Name">Like "Jasper Drill X", "Griffin Pet"</param>
/// <param name="Tag">Internal id of the item</param>
/// <param name="Tier">Rarity of the item without upgrades, can be unknown</param>
/// <param name="Prefix">Words in front of the name on the tooltip, usually the reforge</param>
internal sealed record TooltipItem(string Name, string Tag, string? Tier, string Prefix)
{
    /// <summary>Gemstone slots in the order of the tooltip, empty if they are not known</summary>
    internal IReadOnlyList<ItemSlot> Slots { get; init; } = [];
}

/// <param name="Name">Like "JASPER_0", "COMBAT_1"</param>
/// <param name="IsLocked">If it has to be unlocked before a gemstone can be applied</param>
internal sealed record ItemSlot(string Name, bool IsLocked);

/// <summary>Translates what is written on a tooltip into filters of the auction search</summary>
internal static class TooltipFilters
{
    private static readonly string[] Rarities =
        ["COMMON", "UNCOMMON", "RARE", "EPIC", "LEGENDARY", "MYTHIC", "DIVINE", "SPECIAL", "VERY SPECIAL", "ULTIMATE"];
    private static readonly string[] Romans = ["I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X"];
    /// <summary>Some pets have a counter between the level and the name: "[Lvl 100] [10.4k] Ender Dragon"</summary>
    private static readonly Regex PetName = new(@"^\[Lvl (\d{1,3})\] (?:\[[^\]]*\] )?(.+)$", RegexOptions.CultureInvariant);
    private static readonly string[] PartFilters = ["DrillPartFuelTank", "DrillPartEngine", "DrillPartUpgradeModule", "RodHook", "RodLine", "RodSinker"];
    internal const string ShinyPrefix = "SHINY ";
    /// <summary>The random characters around the rarity of recombobulated items can look like a letter</summary>
    private const string Scrambled = @"\S{1,2}";
    /// <summary>Slots that accept several types of gems, these have an additional filter for the type</summary>
    private static readonly string[] SharedSlots = ["combat", "offensive", "defensive", "mining", "chisel", "universal"];

    /// <summary>Enchantments and attributes that got a new name while the data kept the old one</summary>
    private static readonly Dictionary<string, string> RenamedEnchantments = new()
    {
        ["aiming"] = "Dragon Tracer",
        ["arachno"] = "Arthropod Ruler",
        ["arachno_resistance"] = "Arthropod Resistance",
        ["arcane"] = "Woodsplitter",
        ["double_hook"] = "Crimson Hook",
        ["dragon_hunter"] = "Gravity",
        ["ferocious_mana"] = "Vivacious Vitality",
        ["fishing_experience"] = "Sea Wisdom",
        ["hardened_mana"] = "Hardened Vitality",
        ["life_regeneration"] = "Help From Above",
        ["magmarizer"] = "Pyroclasm",
        ["mana_vampire"] = "Vampiric Vitality",
        ["mending"] = "Vitality",
        ["strong_mana"] = "Strong Vitality",
        ["syphon"] = "Drain",
        ["turbo_cactus"] = "Turbo Cacti",
        ["turbo_coco"] = "Turbo Cocoa",
        ["undead"] = "Undead Ruler"
    };

    /// <summary>Lines that could be the name of the item, the most likely first</summary>
    internal static IEnumerable<(string Name, TooltipReader.Run Run)> NameCandidates(IReadOnlyList<TooltipReader.Line> lines)
    {
        var runs = lines.SelectMany(l => l.Runs).Where(r => r.Height == PixelFont.Default.Height).ToList();
        // a screenshot of the whole window has other text above, the rarity shows where the tooltip is
        return lines.SelectMany(l => l.Runs).Where(r => RarityOf(r) != null).Select(r => FindTitle(r, runs))
            .Concat(lines.Where(l => l.Runs[0].Height == PixelFont.Default.Height).Take(3).Select(l => l.Runs.MaxBy(r => r.Score)))
            // an icon in front of the name can look like a symbol
            .OfType<TooltipReader.Run>().Select(r => (Name: Regex.Replace(r.Text, @"^[^\p{L}\[]+", ""), r))
            .Where(t => t.Name.Count(char.IsLetter) >= 4 && !t.Name.Contains(':')).DistinctBy(t => t.Name).Take(5);
    }

    /// <summary>Items upgraded with fragments are an own item, they only have an additional symbol in the color of the name in front of it</summary>
    /// <param name="title">Name line</param>
    /// <param name="isDyed">Dyed items have a symbol too, it is the first one if there are two</param>
    internal static bool IsFragged(TooltipReader.Run title, bool isDyed = false)
    {
        var first = title.Text.TakeWhile(c => !char.IsLetter(c)).Count();
        return title.Symbol is { } symbol && (!isDyed || title.HasSecondSymbol) && first < title.Colors.Count && GemReader.ColorDistance(symbol, title.Colors[first]) < 40;
    }

    private static TooltipReader.Run? FindTitle(TooltipReader.Run rarity, List<TooltipReader.Run> runs)
    {
        // the mod shows the rarity directly below the name
        if (rarity.Height != PixelFont.Default.Height)
            return runs.Where(r => r.Y < rarity.Y && r.Y > rarity.Y - 20 && r.X < rarity.End + 80 && r.End > rarity.X - 80).MaxBy(r => r.Score);
        // it is in the last line otherwise, all lines start at the same column with at most two empty ones between.
        // The rarity of a recombobulated item and requirements start after a symbol.
        TooltipReader.Run title = rarity;
        foreach (var run in runs.Where(r => r.Y < rarity.Y && Math.Abs(r.X - rarity.X) <= 12).OrderByDescending(r => r.Y))
            if (title.Y - run.Y <= 32)
                title = run;
            else
                break;
        return title;
    }

    /// <returns>The rarity the text starts with, null if it is something else</returns>
    internal static string? RarityOf(TooltipReader.Run run) => Rarities.OrderByDescending(r => r.Length)
        .FirstOrDefault(r => Regex.IsMatch(run.Text, $"^({Scrambled} )?({ShinyPrefix})?{r}( |$)", RegexOptions.CultureInvariant));

    // "LEGENDARY DRILL", the mod has the type in an own tag
    private static (TooltipReader.Run? run, string? rarity) FindRarity(IReadOnlyList<TooltipReader.Line> lines)
        => lines.SelectMany(l => l.Runs).Select(run => (run, rarity: RarityOf(run))).LastOrDefault(r => r.rarity != null);

    /// <returns>The rarity including upgrades, null if it is not on the image</returns>
    internal static string? Rarity(string title, IReadOnlyList<TooltipReader.Line> lines)
    {
        if (FindRarity(lines).rarity is { } rarity)
            return rarity;
        // the end of long tooltips is often cut off, the name has the color of the rarity. The level of pets is grey
        var run = lines.SelectMany(l => l.Runs).FirstOrDefault(r => r.Text.EndsWith(title, StringComparison.Ordinal));
        var color = run?.Colors.ElementAtOrDefault(run.Text.Length - title.Length + (ParsePet(title) == null ? 0 : title.LastIndexOf(']') + 2)) ?? default;
        return GemReader.Quality(color) switch
        {
            "FLAWED" => "UNCOMMON",
            "FINE" => "RARE",
            "FLAWLESS" => color.R >= 230 ? "MYTHIC" : "EPIC",
            "PERFECT" => "LEGENDARY",
            _ => color.Saturation > 0.5 && color.Hue is > 170 and < 190 ? "DIVINE" : null
        };
    }

    internal static (string Name, int Level)? ParsePet(string name)
        => PetName.Match(name) is { Success: true } match ? (match.Groups[2].Value, int.Parse(match.Groups[1].Value)) : null;

    /// <param name="item">The item the tooltip belongs to</param>
    /// <param name="title">Name line of the tooltip</param>
    /// <param name="lines">All text</param>
    /// <param name="slots">Gemstone slots</param>
    /// <param name="stars">Upgrade stars behind the name</param>
    /// <param name="options">Filters available for the item and their values</param>
    internal static Dictionary<string, string> Create(TooltipItem item, string title, IReadOnlyList<TooltipReader.Line> lines,
        GemSlots slots, string? stars, IReadOnlyDictionary<string, List<string>> options)
    {
        var filters = new Dictionary<string, string>();
        AddReforge(item, options, filters);
        AddRarity(item, title, lines, options, filters);
        if (stars != null && options.ContainsKey("Stars"))
            filters["Stars"] = stars;
        AddAbilityScrolls(lines, options, filters);
        AddEnchantments(lines, options, filters);
        UpgradeReader.Add(title, lines, options, filters);
        AddGems(item, slots, options, filters);
        AddUnlockedSlots(item, slots, options, filters);
        foreach (var part in PartFilters.Where(options.ContainsKey))
            if (lines.SelectMany(l => l.Runs).Select(r => FindPart(r.Text, options[part])).FirstOrDefault(p => p != null) is { } found)
                filters[part] = found;
        return filters;
    }

    private static void AddReforge(TooltipItem item, IReadOnlyDictionary<string, List<string>> options, Dictionary<string, string> filters)
    {
        var prefix = Regex.Replace(item.Prefix, "^Shiny ?", "");
        if (prefix.Length > 0 && options.TryGetValue("Reforge", out var reforges)
            && TextMatch.Best(prefix, reforges.Where(r => r is not ("Any" or "None")), ReforgeName) is { } reforge)
            filters["Reforge"] = reforge;
    }

    internal static string ReforgeName(string reforge) => reforge switch
    {
        "aote_stone" => "Warped",
        "warped" => "Hyper",
        "coldfusion" => "Coldfused",
        // "odd_sword", "rich_bow", "jerry_stone"
        _ => Regex.Replace(reforge, "_(sword|bow|stone)$", "")
    };

    private static void AddRarity(TooltipItem item, string title, IReadOnlyList<TooltipReader.Line> lines,
        IReadOnlyDictionary<string, List<string>> options, Dictionary<string, string> filters)
    {
        var rarity = Rarity(title, lines);
        if (ParsePet(title) is { } pet)
        {
            if (options.ContainsKey("PetLevel"))
                filters["PetLevel"] = pet.Level.ToString();
            if (rarity != null && options.TryGetValue("Rarity", out var rarities) && rarities.Contains(rarity))
                filters["Rarity"] = rarity;
            const string heldItem = "Held Item: ";
            if (options.TryGetValue("PetItem", out var petItems)
                && lines.SelectMany(l => l.Runs).FirstOrDefault(r => r.Text.StartsWith(heldItem, StringComparison.Ordinal)) is { } held
                && FindPetItem(held.Text[heldItem.Length..], held.Colors.ElementAtOrDefault(heldItem.Length), petItems) is { } petItem)
                filters["PetItem"] = petItem;
            return;
        }
        if (rarity == null || !options.ContainsKey("Recombobulated"))
            return;
        // recombobulated items have scrambled letters or sparkles around the rarity, which is one higher than normal
        var normal = Array.IndexOf(Rarities, item.Tier?.Replace('_', ' '));
        var run = FindRarity(lines).run;
        var isScrambled = run != null && (run.Decorated || Regex.IsMatch(run.Text, $"^{Scrambled} ({ShinyPrefix})?{rarity} ")
            || run.Symbol != null && Regex.IsMatch(run.Text, $" {Scrambled}$"));
        // pulse rings get a higher rarity by charging them
        if (isScrambled || normal >= 0 && !options.ContainsKey("ThunderCharge") && Array.IndexOf(Rarities, rarity) == normal + 1)
            filters["Recombobulated"] = "true";
    }

    private static string? FindPetItem(string name, Rgb color, List<string> petItems)
    {
        // "Rare Combat Growth Boost" or a blue "Combat Exp Boost" is PET_ITEM_COMBAT_SKILL_BOOST_RARE
        var rarity = GemReader.Quality(color) switch { "ROUGH" => "Common", "FLAWED" => "Uncommon", "FINE" => "Rare", "FLAWLESS" => "Epic", _ => "" };
        var boost = Regex.Match(name, "^(?:(Common|Uncommon|Rare|Epic) )?(Combat|Farming|Fishing|Foraging|Mining) (?:Exp|Growth) Boost$");
        if (boost.Success)
            return TextMatch.Best($"{boost.Groups[2].Value} Skill Boost {(boost.Groups[1].Success ? boost.Groups[1].Value : rarity)}", petItems, i => i.Replace("PET_ITEM_", ""), 1);
        return TextMatch.Best(name, petItems, i => Regex.Replace(i, "^PET_ITEM_|_(COMMON|UNCOMMON)$", ""));
    }

    private static void AddAbilityScrolls(IReadOnlyList<TooltipReader.Line> lines, IReadOnlyDictionary<string, List<string>> options,
        Dictionary<string, string> filters)
    {
        if (!options.TryGetValue("AbilityScroll", out var combinations))
            return;
        string[] scrolls = ["Implosion", "Shadow Warp", "Wither Shield"];
        bool HasAbility(string name) => lines.SelectMany(l => l.Runs).Any(r => r.Text.Contains("Ability: " + name, StringComparison.Ordinal));
        // all of them together become a new ability
        var ids = scrolls.Where(s => HasAbility(s) || HasAbility("Wither Impact")).Select(s => s.ToUpperInvariant().Replace(' ', '_') + "_SCROLL").ToHashSet();
        if (lines.SelectMany(l => l.Runs).Any(r => r.Text.Contains("abilities of a Frog", StringComparison.Ordinal)))
            ids.Add("FROGS_SPIRIT_SCROLL");
        if (ids.Count > 0 && combinations.FirstOrDefault(c => ids.SetEquals(c.Split(' '))) is { } found)
            filters["AbilityScroll"] = found;
    }

    private static void AddEnchantments(IReadOnlyList<TooltipReader.Line> lines, IReadOnlyDictionary<string, List<string>> options,
        Dictionary<string, string> filters)
    {
        var enchantments = options.Where(o => IsEnchantment(o.Key, o.Value)).SelectMany(o => EnchantmentNames(o.Key).Select(name => (o.Key, Name: name)))
            // several filters can have the same name, "experience" is an attribute, "looting" and "vitality" are no longer in use
            .GroupBy(e => TextMatch.Normalize(e.Name)).Select(g => new EnchantmentName(g.Key,
                g.OrderByDescending(e => e.Key.EndsWith("Enchant", StringComparison.Ordinal))
                    .ThenByDescending(e => e.Key.EndsWith("_new", StringComparison.Ordinal)).ThenByDescending(e => RenamedEnchantments.ContainsKey(e.Key)).First().Key))
            .ToList();
        foreach (var line in lines)
        {
            var words = line.Text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            var start = 0;
            for (var i = 1; i < words.Length; i++)
            {
                // the comma behind it can look like a dot when the image is scaled
                var token = words[i].TrimEnd('.', TooltipReader.Unknown);
                if (!int.TryParse(token, System.Globalization.NumberStyles.None, null, out var level))
                    level = Array.IndexOf(Romans, token.Replace('l', 'I').Replace('1', 'I')) + 1;
                if (level <= 0 || level > Romans.Length || i == start)
                    continue;
                var match = Enumerable.Range(Math.Max(start, i - 5), i - Math.Max(start, i - 5))
                    .Select(from => string.Concat(words[from..i]))
                    .Select(name => (Enchantment: TextMatch.Best(name, enchantments, e => e.Name, 0.85), Name: name))
                    .Where(m => m.Enchantment != null).OrderByDescending(m => TextMatch.Similarity(m.Name, m.Enchantment!.Name)).FirstOrDefault();
                if (match.Enchantment != null && level <= int.Parse(options[match.Enchantment.Filter][1]))
                    filters[match.Enchantment.Filter] = level.ToString();
                start = i + 1;
            }
        }
    }

    private sealed record EnchantmentName(string Name, string Filter);

    // enchantments are filtered by level, all other numbers have a higher maximum or an upper case name
    private static bool IsEnchantment(string filter, List<string> values)
        => values.Count == 2 && values[0] == "0" && int.TryParse(values[1], out var highest) && highest <= 20
            && (char.IsLower(filter[0]) || filter.EndsWith("Enchant", StringComparison.Ordinal));

    private static IEnumerable<string> EnchantmentNames(string filter)
    {
        const string ultimate = "ultimate_";
        yield return Regex.Replace(Regex.Replace(filter, "(Enchant|_new)$", ""), "(?<=[a-z])(?=[A-Z])", "_");
        if (filter.StartsWith(ultimate, StringComparison.Ordinal))
            yield return filter[ultimate.Length..];
        if (RenamedEnchantments.TryGetValue(filter, out var name))
            yield return name;
    }

    /// <summary>Name as shown in the game, "looting_new" is "Looting" and "ultimate_flowstate" is "Flowstate"</summary>
    internal static string EnchantmentTitle(string filter)
    {
        if (RenamedEnchantments.TryGetValue(filter, out var name))
            return name;
        var names = EnchantmentNames(filter).ToList();
        // the only ones that keep the word
        return FilterNames.Title(filter is "ultimate_wise" or "ultimate_jerry" ? names[0] : names[^1]);
    }

    /// <summary>Id of the enchantment in the prices, these still use the old names</summary>
    internal static string EnchantmentTag(string filter)
    {
        if (filter == "prismatic")
            return "PRISTINE";
        var renamed = RenamedEnchantments.FirstOrDefault(r => TextMatch.Normalize(r.Value) == TextMatch.Normalize(filter)).Key;
        // ExperienceEnchant, ManaStealEnchant
        return (renamed ?? Regex.Replace(Regex.Replace(filter, "Enchant$", ""), "(?<=[a-z])(?=[A-Z])", "_")).ToUpperInvariant();
    }

    private static void AddGems(TooltipItem item, GemSlots slots, IReadOnlyDictionary<string, List<string>> options, Dictionary<string, string> filters)
    {
        var gems = slots.Gems.ToList();
        var withoutSlot = new List<Gem>();
        foreach (var (gem, index) in slots.All.Select((s, i) => (s.Gem, i)))
        {
            if (gem == null)
                continue;
            if (item.Slots.Count == slots.Count && AddKnownSlot(gem, item.Slots[index].Name, options, filters))
                continue;
            var slot = gem.Type == null ? null : FindSlot(gem.Type, options, filters);
            if (slot == null)
            {
                withoutSlot.Add(gem);
                continue;
            }
            filters[slot + "Gem"] = gem.Quality;
            if (options.ContainsKey(slot + "GemType"))
                filters[slot + "GemType"] = gem.Type!;
        }
        // the number of good gems is still known if it is not clear where they belong
        foreach (var (quality, filter) in new[] { ("PERFECT", "PerfectGemsCount"), ("FLAWLESS", "FlawlessGemsCount") })
            if (withoutSlot.Any(g => g.Quality == quality) && options.ContainsKey(filter))
                filters[filter] = gems.Count(g => g.Quality == quality).ToString();
    }

    private static bool AddKnownSlot(Gem gem, string name, IReadOnlyDictionary<string, List<string>> options, Dictionary<string, string> filters)
    {
        var slot = name.ToLowerInvariant().Replace("_", "");
        var isShared = options.TryGetValue(slot + "GemType", out var types);
        // some items got other slots and kept the old gemstones
        if (!options.ContainsKey(slot + "Gem") || filters.ContainsKey(slot + "Gem") || !isShared && gem.Type != name.Split('_')[0])
            return false;
        filters[slot + "Gem"] = gem.Quality;
        if (isShared && gem.Type != null && types!.Contains(gem.Type))
            filters[slot + "GemType"] = gem.Type;
        return true;
    }

    /// <returns>Names of all slots that were unlocked, null if they are not known</returns>
    internal static List<string>? UnlockedSlots(TooltipItem item, GemSlots slots)
        => item.Slots.Count != slots.Count ? null
            : item.Slots.Where((s, i) => s.IsLocked && slots.All[i].IsUnlocked).Select(s => s.Name).Order(StringComparer.Ordinal).ToList();

    private static void AddUnlockedSlots(TooltipItem item, GemSlots slots, IReadOnlyDictionary<string, List<string>> options, Dictionary<string, string> filters)
    {
        // a gemstone already needs an unlocked slot
        if (slots.Empty == 0 || !options.ContainsKey("UnlockedSlots") || !options.TryGetValue("UnlockedSlotsMatch", out var combinations))
            return;
        if (UnlockedSlots(item, slots) is { } names)
        {
            var match = string.Join(',', names);
            // it matters which ones if there are others left
            if (names.Count < item.Slots.Count(s => s.IsLocked) && combinations.Contains(match))
                filters["UnlockedSlotsMatch"] = match;
            else if (names.Count > 0)
                filters["UnlockedSlots"] = names.Count.ToString();
            return;
        }
        // the number does not include slots that never have to be unlocked, like amber on drills: they are on no item
        // in the list of unlocked slots, and there are more slots than anyone unlocked
        var neverUnlocked = options.Keys.Where(k => Regex.IsMatch(k, @"^[a-z]+\dGem$"))
            .Count(k => !combinations.Any(c => c.Contains(Regex.Replace(k[..^3], @"(\d)$", "_$1"), StringComparison.OrdinalIgnoreCase)));
        var mostUnlocked = combinations.Max(c => c.Count(l => l == '_' && !c.StartsWith("TAG", StringComparison.Ordinal)));
        var unlocked = slots.Gems.Count() + slots.Empty - Math.Clamp(slots.Count - mostUnlocked, 0, neverUnlocked);
        if (unlocked > 0)
            filters["UnlockedSlots"] = unlocked.ToString();
    }

    private static string? FindSlot(string type, IReadOnlyDictionary<string, List<string>> options, Dictionary<string, string> filters)
    {
        bool IsFree(string slot) => options.ContainsKey(slot + "Gem") && !filters.ContainsKey(slot + "Gem");
        return Enumerable.Range(0, 5).Select(i => type.ToLowerInvariant() + i).FirstOrDefault(IsFree)
            ?? SharedSlots.SelectMany(s => Enumerable.Range(0, 3).Select(i => s + i))
                .FirstOrDefault(s => IsFree(s) && options.TryGetValue(s + "GemType", out var types) && types.Contains(type));
    }

    /// <summary>GOBLIN_OMELETTE_BLUE_CHEESE is written as "Blue Cheese Goblin Omelette Part"</summary>
    private static string? FindPart(string line, List<string> parts)
    {
        var words = line.Replace("Goblin Egg", "Goblin Omelette").Replace("Spooky Hook", "Phantom Hook").Split(' ', '-').Select(TextMatch.Normalize).Where(w => w.Length > 0).ToHashSet();
        return parts.Where(p => p.Contains('_') && p.ToLowerInvariant().Split('_').All(words.Contains))
            .Where(p => words.Count <= p.Split('_').Length + 1).MaxBy(p => p.Length);
    }
}
