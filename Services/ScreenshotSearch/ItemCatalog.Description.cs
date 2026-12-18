using System.Text.RegularExpressions;

namespace Coflnet.DiscordBot.ScreenshotSearch;

internal sealed partial class ItemCatalog
{
    private const RegexOptions DescriptionOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex DescriptionWords = new(@"[\p{L}\p{N}]+(?:['’][\p{L}\p{N}]+)*\+?", RegexOptions.CultureInvariant);
    private static readonly Regex SalePrefix = new(@"^(?:wts|wtb|selling|buying)\b[:\s-]*", DescriptionOptions);
    private static readonly Regex SaleSuffix = new(@"\s+(?:dm (?:me|with offers)|pm me|taking offers)\b.*$", DescriptionOptions);
    private static readonly Regex StarCount = new(@"\b(10|[1-9])\s*[- ]?\s*(?:stars?\b|\u2605)", DescriptionOptions);

    internal (TooltipItem Item, string Title)? FindDescription(string text)
    {
        var description = SaleSuffix.Replace(SalePrefix.Replace(text.Trim(), ""), "");
        var words = DescriptionWords.Matches(description).Take(32).Select(m => m.Value).ToArray();
        if (words.Length == 0)
            return null;
        var allowFirstWord = words.Length == 1 || SalePrefix.IsMatch(text.TrimStart());

        var phrases = (from start in Enumerable.Range(0, words.Length)
                       from count in Enumerable.Range(1, Math.Min(6, words.Length - start))
                       where count > 1 || start == 0 && allowFirstWord
                       let name = string.Join(' ', words, start, count)
                       let key = TextMatch.Normalize(name)
                       where key.Length >= 3
                       select (Name: name, Key: key, Words: count, Prefix: start == 0 ? "" : words[start - 1])).ToList();

        var exact = phrases.SelectMany(phrase => byName[phrase.Key]
            .Select(candidate => (Candidate: candidate, Phrase: phrase, Score: phrase.Key.Length * 2
                + (candidate.Name.Equals(phrase.Name, StringComparison.OrdinalIgnoreCase) ? 1 : 0)))).ToList();
        if (exact.Count > 0)
        {
            var best = exact.MaxBy(match => match.Score);
            return exact.Any(match => match.Score == best.Score && match.Candidate.Item.Tag != best.Candidate.Item.Tag)
                ? null : Result(best.Candidate, best.Phrase.Name, best.Phrase.Prefix);
        }

        var fuzzy = (from phrase in phrases
                     where phrase.Key.Length >= 8 && (phrase.Words >= 2 || words.Length == 1)
                     from candidate in candidates
                     where candidate.Words == phrase.Words && Math.Abs(candidate.Key.Length - phrase.Key.Length) <= 2
                     let score = TextMatch.SimilarityNormalized(phrase.Key, candidate.Key)
                     where score >= 0.9
                     select (Candidate: candidate, Phrase: phrase, Score: score)).ToList();
        if (fuzzy.Count == 0)
            return null;
        var closest = fuzzy.MaxBy(match => match.Score);
        return fuzzy.Any(match => match.Score == closest.Score && match.Candidate.Item.Tag != closest.Candidate.Item.Tag)
            ? null : Result(closest.Candidate, closest.Phrase.Name, closest.Phrase.Prefix);

        static (TooltipItem, string) Result(Candidate match, string title, string prefix) =>
            (new(DisplayName(match.Item), match.Item.Tag, null, prefix), title);
    }

    internal void AddDescriptionFilters(string text, TooltipItem item, IDictionary<string, List<string>> options, Dictionary<string, string> filters)
    {
        if (options.ContainsKey("Stars") && DescriptionStars(text) is { } stars)
            filters["Stars"] = stars;
        if (options.TryGetValue("Reforge", out var reforges) && item.Prefix.Length > 0
            && reforges.FirstOrDefault(r => r is not ("Any" or "None") && TextMatch.Similarity(item.Prefix, TooltipFilters.ReforgeName(r)) == 1) is { } reforge)
            filters["Reforge"] = reforge;

        foreach (var filter in options.Keys.Where(UpgradeReader.IsRune))
        {
            var rune = Regex.Match(text, $@"\b{Regex.Escape(UpgradeReader.RuneName(filter))}\s+rune\b(?:\s+(III|II|I|[1-3])\b)?", DescriptionOptions);
            if (rune.Success)
                filters[filter] = rune.Groups[1].Value.ToUpperInvariant() switch { "" => ">0", "I" => "1", "II" => "2", "III" => "3", var level => level };
        }

        var textWords = " " + DescriptionPhrase(text) + " ";
        bool Mentions(string phrase) => textWords.Contains(" " + DescriptionPhrase(phrase) + " ", StringComparison.OrdinalIgnoreCase);
        if (options.TryGetValue("PetItem", out var petItems))
        {
            var mentioned = petItems.Where(id => byTag.TryGetValue(id, out var entry) && (Mentions(entry.Name)
                || id == "PET_ITEM_TIER_BOOST" && Mentions("Tier Booster"))).Take(2).ToList();
            if (mentioned.Count == 1)
                filters["PetItem"] = mentioned[0];
        }

        var pet = byTag.TryGetValue(item.Tag, out var entryForItem) && IsPet(entryForItem);
        var skinFilter = pet ? "PetSkin" : "Skin";
        if (options.TryGetValue(skinFilter, out var skins))
        {
            var mentioned = skins.Where(id =>
            {
                if (!byTag.TryGetValue(pet ? PetSkinPrefix + id : id, out var entry))
                    return false;
                var name = entry.Name.EndsWith(" Skin", StringComparison.OrdinalIgnoreCase) ? entry.Name[..^5] : entry.Name;
                return Mentions(name) || name.EndsWith(" " + item.Name, StringComparison.OrdinalIgnoreCase)
                    && Mentions(name.Insert(name.Length - item.Name.Length, "applied "));
            }).Take(2).ToList();
            if (mentioned.Count == 1)
                filters[skinFilter] = mentioned[0];
        }
    }

    private static string DescriptionPhrase(string text)
        => string.Join(' ', DescriptionWords.Matches(text).Select(m => m.Value));

    private static string? DescriptionStars(string text)
    {
        var stars = StarCount.Matches(text).Select(m => m.Groups[1].Value).Distinct().Take(2).ToList();
        return stars.Count == 1 ? stars[0] : null;
    }
}
