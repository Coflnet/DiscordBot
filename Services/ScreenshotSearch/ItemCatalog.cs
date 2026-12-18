using System.Text.RegularExpressions;

namespace Coflnet.DiscordBot.ScreenshotSearch;

internal sealed partial class ItemCatalog
{
    internal sealed record Entry(string Name, string Tag);

    private sealed record Candidate(Entry Item, string Name, string Key, int Words);
    private sealed record Query(string Name, string Key, int Words, string Prefix);

    private const int MaxReforgeWords = 2;
    private const string FraggedPrefix = "STARRED_";
    private const string PetSkinPrefix = "PET_SKIN_";
    private readonly Dictionary<string, Entry> byTag;
    private readonly Candidate[] candidates;
    private readonly ILookup<string, Candidate> byName;

    internal ItemCatalog(IEnumerable<Entry> items)
    {
        byTag = items.Where(i => !string.IsNullOrWhiteSpace(i.Name) && i.Name != "null" && !string.IsNullOrWhiteSpace(i.Tag))
            .DistinctBy(i => i.Tag).ToDictionary(i => i.Tag);
        // A fragged item with a base tag is selected after matching the base name.
        candidates = byTag.Values.Where(i => !IsFragged(i) || !byTag.ContainsKey(i.Tag[FraggedPrefix.Length..]))
            .Select(i =>
            {
                var name = Regex.Replace(DisplayName(i), @"^\W+ ", "");
                return new Candidate(i, name, TextMatch.Normalize(name), name.Count(c => c == ' ') + 1);
            }).Where(c => c.Key.Length > 0).ToArray();
        byName = candidates.ToLookup(c => c.Key);
    }

    internal TooltipItem? FindItem(string title, bool isFragged)
    {
        var pet = TooltipFilters.ParsePet(title);
        var name = Regex.Replace(pet?.Name ?? title, "Pulse (Relic|Artifact|Heirloom)$", "Pulse Ring", RegexOptions.IgnoreCase);
        var withoutSuffix = Regex.Replace(name, @" \(.*\)$", "");
        var queries = Queries(name, pet == null ? MaxReforgeWords : 0);
        if (withoutSuffix != name)
            queries = queries.Concat(Queries(withoutSuffix, pet == null ? MaxReforgeWords : 0));
        var (match, prefix) = Find(queries.ToArray(), c => (isFragged || !IsFragged(c.Item)) && (pet == null || IsPet(c.Item)), 0.85);
        if (match == null)
            return null;

        var item = match.Item;
        if (isFragged && !IsFragged(item) && byTag.TryGetValue(FraggedPrefix + item.Tag, out var starred))
            item = starred;
        var display = DisplayName(item);
        if (IsFragged(item) && !display.StartsWith("⚚ ", StringComparison.Ordinal))
            display = "⚚ " + display;
        if (pet != null && !display.EndsWith(" Pet", StringComparison.OrdinalIgnoreCase))
            display += " Pet";
        return new(display, item.Tag, null, prefix);
    }

    internal string? FindSkin(string name, bool pet)
    {
        var queries = Queries(name, 0);
        // A few older pet skin names omit the Skin suffix in the catalogue.
        if (pet && name.EndsWith(" Skin", StringComparison.OrdinalIgnoreCase))
            queries = queries.Concat(Queries(name[..^" Skin".Length], 0));
        var (match, _) = Find(queries.ToArray(), c => pet
            ? c.Item.Tag.StartsWith(PetSkinPrefix, StringComparison.Ordinal)
            : !c.Item.Tag.StartsWith(PetSkinPrefix, StringComparison.Ordinal) && c.Name.EndsWith(" Skin", StringComparison.OrdinalIgnoreCase), 0.8);
        return match?.Item.Tag;
    }

    private static IEnumerable<Query> Queries(string name, int maxSkip)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var skip = 0; skip <= maxSkip && skip < words.Length; skip++)
        {
            var suffix = string.Join(' ', words[skip..]);
            var key = TextMatch.Normalize(suffix);
            if (key.Length >= 3)
                yield return new(suffix, key, words.Length - skip, string.Join(' ', words[..skip]));
        }
    }

    private (Candidate? Match, string Prefix) Find(Query[] queries, Func<Candidate, bool> include, double minimum)
    {
        foreach (var query in queries)
        {
            // Punctuation can distinguish items with the same normalized name, such as Beach Chair+.
            var (candidate, found) = Best(byName[query.Key].Where(include),
                c => string.Equals(c.Name, query.Name, StringComparison.OrdinalIgnoreCase) ? 2 : 1, 1);
            if (found)
                return (candidate, query.Prefix);
        }
        foreach (var query in queries)
        {
            var (candidate, found) = Best(candidates.Where(c => c.Words == query.Words && include(c)), c =>
            {
                var longest = Math.Max(c.Key.Length, query.Key.Length);
                var shortest = Math.Min(c.Key.Length, query.Key.Length);
                return (double)shortest / longest < minimum ? 0 : TextMatch.SimilarityNormalized(query.Key, c.Key);
            }, minimum);
            if (found)
                return (candidate, query.Prefix);
        }
        return (null, "");
    }

    private static (Candidate? Match, bool Found) Best(IEnumerable<Candidate> items, Func<Candidate, double> score, double minimum)
    {
        Candidate? best = null;
        var bestScore = double.NegativeInfinity;
        foreach (var item in items)
        {
            var current = score(item);
            if (current < minimum || current < bestScore)
                continue;
            best = current > bestScore ? item : null; // Equal scores leave the tag ambiguous.
            bestScore = current;
        }
        return (best, bestScore >= minimum);
    }

    private static string DisplayName(Entry item) => item.Name.Replace("⭐ ", "");

    private static bool IsFragged(Entry item) => item.Tag.StartsWith(FraggedPrefix, StringComparison.Ordinal);

    private static bool IsPet(Entry item) => item.Tag.StartsWith("PET_", StringComparison.Ordinal)
        && !item.Tag.StartsWith("PET_ITEM_", StringComparison.Ordinal) && !item.Tag.StartsWith(PetSkinPrefix, StringComparison.Ordinal);
}
