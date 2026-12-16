using System.Text.RegularExpressions;

namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <param name="Name">Like "Jasper Drill X", "Griffin Pet"</param>
/// <param name="Tag">Internal id of the item</param>
/// <param name="Tier">Rarity of the item without upgrades, can be unknown</param>
/// <param name="Prefix">Words in front of the name on the tooltip, usually the reforge</param>
internal sealed record TooltipItem(string Name, string Tag, string? Tier, string Prefix);

/// <summary>Translates what is written on a tooltip into filters of the auction search</summary>
internal static class TooltipFilters
{
    private static readonly string[] Rarities =
        ["COMMON", "UNCOMMON", "RARE", "EPIC", "LEGENDARY", "MYTHIC", "DIVINE", "SPECIAL", "VERY SPECIAL", "ULTIMATE"];
    private static readonly string[] Romans = ["I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X"];
    private static readonly Regex PetName = new(@"^\[Lvl (\d{1,3})\] (.+)$", RegexOptions.CultureInvariant);
    private static readonly string[] PartFilters = ["DrillPartFuelTank", "DrillPartEngine", "DrillPartUpgradeModule"];
    /// <summary>Slots that accept several types of gems, these have an additional filter for the type</summary>
    private static readonly string[] SharedSlots = ["combat", "offensive", "defensive", "mining", "chisel", "universal"];

    /// <summary>Enchantments that got a new name while the data kept the old one</summary>
    private static readonly Dictionary<string, string> RenamedEnchantments = new()
    {
        ["aiming"] = "Dragon Tracer",
        ["arcane"] = "Woodsplitter",
        ["dragon_hunter"] = "Gravity",
        ["ferocious_mana"] = "Vivacious Vitality",
        ["hardened_mana"] = "Hardened Vitality",
        ["magmarizer"] = "Pyroclasm",
        ["mana_vampire"] = "Vampiric Vitality",
        ["strong_mana"] = "Strong Vitality",
        ["syphon"] = "Drain",
        ["turbo_coco"] = "Turbo Cocoa"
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

    private static TooltipReader.Run? FindTitle(TooltipReader.Run rarity, List<TooltipReader.Run> runs)
    {
        // the mod shows the rarity directly below the name
        if (rarity.Height != PixelFont.Default.Height)
            return runs.Where(r => r.Y < rarity.Y && r.Y > rarity.Y - 20 && r.X < rarity.End + 80 && r.End > rarity.X - 80).MaxBy(r => r.Score);
        // it is in the last line otherwise, all lines start at the same column with at most two empty ones between.
        // The rarity of a recombobulated item starts after a symbol.
        TooltipReader.Run title = rarity;
        foreach (var run in runs.Where(r => r.Y < rarity.Y && r.X <= rarity.X + 1 && r.X >= rarity.X - 12).OrderByDescending(r => r.Y))
            if (title.Y - run.Y <= 32)
                title = run;
            else
                break;
        return title;
    }

    /// <returns>The rarity the text starts with, null if it is something else</returns>
    internal static string? RarityOf(TooltipReader.Run run) => Rarities.OrderByDescending(r => r.Length)
        .FirstOrDefault(r => run.Text == r || run.Text.StartsWith(r + " ", StringComparison.Ordinal));

    // "LEGENDARY DRILL", the mod has the type in an own tag
    private static (TooltipReader.Run run, string? rarity) FindRarity(IReadOnlyList<TooltipReader.Line> lines)
        => lines.SelectMany(l => l.Runs).Select(run => (run, rarity: RarityOf(run))).LastOrDefault(r => r.rarity != null);

    /// <returns>The rarity including upgrades, null if it is not on the image</returns>
    internal static string? Rarity(IReadOnlyList<TooltipReader.Line> lines) => FindRarity(lines).rarity;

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
        AddGems(slots.Gems, options, filters);
        AddUnlockedSlots(slots, options, filters);
        foreach (var part in PartFilters.Where(options.ContainsKey))
            if (lines.SelectMany(l => l.Runs).Select(r => FindPart(r.Text, options[part])).FirstOrDefault(p => p != null) is { } found)
                filters[part] = found;
        return filters;
    }

    private static void AddReforge(TooltipItem item, IReadOnlyDictionary<string, List<string>> options, Dictionary<string, string> filters)
    {
        if (item.Prefix.Length > 0 && options.TryGetValue("Reforge", out var reforges)
            && TextMatch.Best(item.Prefix, reforges.Where(r => r is not ("Any" or "None")), r => r) is { } reforge)
            filters["Reforge"] = reforge;
    }

    private static void AddRarity(TooltipItem item, string title, IReadOnlyList<TooltipReader.Line> lines,
        IReadOnlyDictionary<string, List<string>> options, Dictionary<string, string> filters)
    {
        var found = FindRarity(lines);
        if (ParsePet(title) is { } pet)
        {
            if (options.ContainsKey("PetLevel"))
                filters["PetLevel"] = pet.Level.ToString();
            if (found.rarity != null && options.TryGetValue("Rarity", out var rarities) && rarities.Contains(found.rarity))
                filters["Rarity"] = found.rarity;
            const string heldItem = "Held Item: ";
            if (options.TryGetValue("PetItem", out var petItems)
                && lines.SelectMany(l => l.Runs).FirstOrDefault(r => r.Text.StartsWith(heldItem, StringComparison.Ordinal)) is { } held
                && TextMatch.Best(held.Text[heldItem.Length..], petItems, i => i.Replace("PET_ITEM_", "")) is { } petItem)
                filters["PetItem"] = petItem;
            return;
        }
        if (found.rarity == null || !options.ContainsKey("Recombobulated"))
            return;
        // recombobulated items have scrambled letters or sparkles around the rarity, which is one higher than normal
        var normal = Array.IndexOf(Rarities, item.Tier?.Replace('_', ' '));
        if (found.run.Decorated || normal >= 0 && Array.IndexOf(Rarities, found.rarity) == normal + 1)
            filters["Recombobulated"] = "true";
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
        if (ids.Count > 0 && combinations.FirstOrDefault(c => ids.SetEquals(c.Split(' '))) is { } found)
            filters["AbilityScroll"] = found;
    }

    private static void AddEnchantments(IReadOnlyList<TooltipReader.Line> lines, IReadOnlyDictionary<string, List<string>> options,
        Dictionary<string, string> filters)
    {
        var enchantments = options.Where(o => IsEnchantment(o.Key, o.Value)).SelectMany(o => EnchantmentNames(o.Key).Select(name => (o.Key, Name: name)))
            // several filters can have the same name, "experience" is an attribute and "looting" is no longer in use
            .GroupBy(e => TextMatch.Normalize(e.Name)).Select(g => new EnchantmentName(g.Key,
                g.OrderByDescending(e => e.Key.EndsWith("Enchant", StringComparison.Ordinal)).ThenByDescending(e => e.Key.EndsWith("_new", StringComparison.Ordinal)).First().Key))
            .ToList();
        foreach (var line in lines)
        {
            var words = line.Text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            var start = 0;
            for (var i = 1; i < words.Length; i++)
            {
                var level = Array.IndexOf(Romans, words[i].Replace('l', 'I').Replace('1', 'I')) + 1;
                if (level == 0 || i == start)
                    continue;
                var match = Enumerable.Range(Math.Max(start, i - 5), i - Math.Max(start, i - 5))
                    .Select(from => string.Concat(words[from..i]))
                    .Select(name => (Enchantment: TextMatch.Best(name, enchantments, e => e.Name, 0.85), Name: name))
                    .Where(m => m.Enchantment != null).OrderByDescending(m => TextMatch.Similarity(m.Name, m.Enchantment!.Name)).FirstOrDefault();
                if (match.Enchantment != null)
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

    private static void AddGems(IReadOnlyList<Gem> gems, IReadOnlyDictionary<string, List<string>> options, Dictionary<string, string> filters)
    {
        var withoutSlot = new List<Gem>();
        foreach (var gem in gems)
        {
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

    private static void AddUnlockedSlots(GemSlots slots, IReadOnlyDictionary<string, List<string>> options, Dictionary<string, string> filters)
    {
        // a gemstone already needs an unlocked slot
        if (slots.Empty == 0 || !options.ContainsKey("UnlockedSlots") || !options.TryGetValue("UnlockedSlotsMatch", out var combinations))
            return;
        // the number does not include slots that never have to be unlocked, like amber on drills: they are on no item
        // in the list of unlocked slots, and there are more slots than anyone unlocked
        var neverUnlocked = options.Keys.Where(k => Regex.IsMatch(k, @"^[a-z]+\dGem$"))
            .Count(k => !combinations.Any(c => c.Contains(Regex.Replace(k[..^3], @"(\d)$", "_$1"), StringComparison.OrdinalIgnoreCase)));
        var mostUnlocked = combinations.Max(c => c.Count(l => l == '_' && !c.StartsWith("TAG", StringComparison.Ordinal)));
        var unlocked = slots.Gems.Count + slots.Empty - Math.Clamp(slots.Count - mostUnlocked, 0, neverUnlocked);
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
        var words = line.Split(' ', '-').Select(TextMatch.Normalize).Where(w => w.Length > 0).ToHashSet();
        return parts.Where(p => p.Contains('_') && p.ToLowerInvariant().Split('_').All(words.Contains))
            .Where(p => words.Count <= p.Split('_').Length + 1).MaxBy(p => p.Length);
    }
}
