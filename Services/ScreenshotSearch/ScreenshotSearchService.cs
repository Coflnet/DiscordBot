using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <param name="Title">The name as written on the tooltip</param>
/// <param name="Item">The item it belongs to</param>
/// <param name="Filters">Recognized filters, keys and values as used by the auction search</param>
/// <param name="Shown">The most valuable filters</param>
/// <param name="HiddenCount">How many filters are not in <paramref name="Shown"/></param>
/// <param name="TotalCount">Active auctions matching all filters, null if it could not be loaded</param>
/// <param name="Cheapest">The cheapest of them</param>
/// <param name="MatchesShown">If no auction matches all filters and these match the ones in <paramref name="Shown"/></param>
/// <param name="Lowball">What to pay when lowballing, null if there is no price for it</param>
internal sealed record ScreenshotSearchResult(string Title, TooltipItem Item, IReadOnlyDictionary<string, string> Filters,
    IReadOnlyList<FilterNames.Entry> Shown, int HiddenCount, int? TotalCount, IReadOnlyList<ScreenshotSearchService.Auction> Cheapest, bool MatchesShown = false, Lowball? Lowball = null)
{
    internal string Url => ScreenshotSearchService.SearchUrl(Item.Tag, Filters);
    /// <summary>Only searches for the filters in <see cref="Shown"/></summary>
    internal string MostValuableUrl => ScreenshotSearchService.SearchUrl(Item.Tag, Shown.SelectMany(f => f.Filters));
}

/// <summary>Turns a screenshot of an item into an auction search</summary>
public sealed class ScreenshotSearchService
{
    internal const string HttpClientName = "screenshot-search";
    internal const string Website = "https://sky.coflnet.com";
    private const int MaxReforgeWords = 2;

    internal sealed record Auction(string Uuid, string ItemName, long StartingBid, long HighestBidAmount, bool Bin)
    {
        internal long Price => Math.Max(StartingBid, HighestBidAmount);
    }
    private sealed record SearchItem(string Name, string Id, string Type, string? Tier);
    private sealed record ItemDefinitions(List<ItemDefinition> Items);
    private sealed record ItemDefinition(string Id, [property: JsonPropertyName("gemstone_slots")] List<SlotDefinition>? GemstoneSlots);
    private sealed record SlotDefinition([property: JsonPropertyName("slot_type")] string SlotType, List<object>? Costs);
    private sealed record SlotCache(Dictionary<string, List<ItemSlot>> Slots, DateTime LoadedAt);
    private sealed record FilterOption(string Name, List<string> Options);
    private sealed record PriceCache(Dictionary<string, long> Prices, DateTime LoadedAt);
    private sealed record AuctionPage(List<Auction> Items, int TotalCount);

    private readonly IHttpClientFactory httpClients;
    private readonly string apiUrl;
    private readonly string? settingsUrl;
    private readonly ILogger<ScreenshotSearchService> logger;
    private readonly ConcurrentDictionary<string, Rgb?[]> gemIcons = new();
    // the api updates them every 10 minutes
    private static readonly TimeSpan PriceCacheTime = TimeSpan.FromMinutes(10);
    private PriceCache? priceCache;
    // only changes with game updates
    private const string ItemDefinitionsUrl = "https://api.hypixel.net/v2/resources/skyblock/items";
    private static readonly TimeSpan SlotCacheTime = TimeSpan.FromDays(1);
    private SlotCache? slotCache;

    public ScreenshotSearchService(IHttpClientFactory httpClients, IConfiguration configuration, ILogger<ScreenshotSearchService> logger)
    {
        this.httpClients = httpClients;
        this.logger = logger;
        apiUrl = configuration["API_BASE_URL"]!.TrimEnd('/');
        settingsUrl = configuration["SETTINGS_BASE_URL"]?.TrimEnd('/');
    }

    /// <param name="data">The image</param>
    /// <param name="userId">Whose lowball settings to use</param>
    /// <param name="settings">Which filters are the most valuable ones</param>
    /// <param name="cancellationToken">Stops the search</param>
    /// <returns>null if there is no known item on the image</returns>
    internal async Task<ScreenshotSearchResult?> Search(byte[] data, string userId, ScreenshotSearchSettings settings, CancellationToken cancellationToken)
    {
        var (image, lines, websiteStars) = await Task.Run<(TooltipImage?, List<TooltipReader.Line>, string?)>(() =>
        {
            if (Pixels.Load(data) is not { } pixels)
                return (null, [], null);
            if (SkyCryptReader.Read(pixels) is { } tooltip)
                return (null, tooltip.Lines, tooltip.Stars);
            var image = TooltipImage.FromPixels(pixels.Data, pixels.Width, pixels.Height);
            return (image, TooltipReader.Read(image), null);
        }, cancellationToken);

        foreach (var (title, run) in TooltipFilters.NameCandidates(lines))
        {
            var item = await FindItem(title, TooltipFilters.IsFragged(run, UpgradeReader.IsDyed(lines)), cancellationToken);
            if (item == null)
                continue;
            var options = (await Get<List<FilterOption>>($"{apiUrl}/api/filter/options?itemTag={Uri.EscapeDataString(item.Tag)}", cancellationToken))
                .ToDictionary(o => o.Name, o => o.Options);
            var slots = await GemReader.Read(lines, image, (quality, type) => GetGemIcon(quality, type, cancellationToken));
            if (slots.Count > 0)
                item = item with { Slots = await GetSlots(item.Tag, cancellationToken) };
            var filters = TooltipFilters.Create(item, title, lines, slots, image == null ? websiteStars : StarReader.Read(run, image), options);
            await AddSkin(title, lines, options, filters, cancellationToken);
            var auctionsTask = FindAuctions(item.Tag, filters, cancellationToken);
            var lowballTask = GetLowball(item, TooltipFilters.Rarity(title, lines) ?? item.Tier, filters,
                TooltipFilters.UnlockedSlots(item, slots), userId, cancellationToken);
            var prices = await GetPrices(cancellationToken);
            var all = FilterNames.Describe(filters, prices ?? []);
            // without prices it is not known which ones are valuable
            var shown = prices == null ? all : FilterNames.MostValuable(all, settings.MinCraftCost, settings.MaxFilters);
            var auctions = await auctionsTask;
            var matchesShown = auctions?.TotalCount == 0 && shown.Count > 0 && shown.Count < all.Count;
            if (matchesShown)
                auctions = await FindAuctions(item.Tag, shown.SelectMany(f => f.Filters), cancellationToken);
            return new(title, item, filters, shown, all.Count - shown.Count, auctions?.TotalCount, auctions?.Items ?? [], matchesShown, await lowballTask);
        }
        return null;
    }

    internal async Task<TooltipItem?> FindItem(string title, bool isFragged, CancellationToken cancellationToken)
    {
        var name = TooltipFilters.ParsePet(title) is { } pet ? pet.Name + " Pet" : Regex.Replace(title, @" \(.*\)$", "");
        // charging it changes the name
        name = Regex.Replace(name, "Pulse (Relic|Artifact|Heirloom)$", "Pulse Ring");
        var words = name.Split(' ');
        // the search does not know reforges, so the first words are left out until there is a match
        for (var skip = 0; skip <= Math.Min(MaxReforgeWords, words.Length - 1); skip++)
        {
            var text = string.Join(' ', words[skip..]);
            if (text.Length < 3)
                break;
            var results = (await SearchItems(text, cancellationToken)).ToList();
            // fragged items are called "⚚ Daedalus Blade"
            var candidates = results
                .Select(r => (Item: r, Name: Regex.Replace(r.Name, @"^\W+ ", "")))
                .Select(r => (r.Item, r.Name, Words: r.Name.Split(' ').Length)).Where(c => c.Words <= words.Length - skip)
                .Where(c => TextMatch.Similarity(string.Join(' ', words[^c.Words..]), c.Name) >= 0.85)
                // "Strong Dragon Helmet" is an item itself, so prefer the one covering most of the name
                .OrderByDescending(c => c.Words).ToList();
            if (candidates.Count == 0)
                continue;
            var (item, _, count) = candidates[0];
            if (isFragged)
                item = results.Find(r => r.Id == "STARRED_" + item.Id) ?? item;
            // the search can find only the fragged one
            else if (item.Id.StartsWith("STARRED_", StringComparison.Ordinal))
            {
                if (candidates.Find(c => c.Item.Id == item.Id["STARRED_".Length..]).Item is not { } normal)
                    continue;
                item = normal;
            }
            return new(item.Name, item.Id, item.Tier, string.Join(' ', words[..^count]));
        }
        return null;
    }

    private async Task<IEnumerable<SearchItem>> SearchItems(string text, CancellationToken cancellationToken)
        => (await Get<List<SearchItem>>($"{apiUrl}/api/item/search/{Uri.EscapeDataString(text)}", cancellationToken)).Where(r => r.Type == "item")
            .Select(r => r with { Name = r.Name.Replace(" - bazaar", "").Replace(" - not on ah", "").Replace("⭐ ", "") });

    /// <summary>The tooltip only has the name of the skin, the filter needs its id</summary>
    private async Task AddSkin(string title, List<TooltipReader.Line> lines, Dictionary<string, List<string>> options,
        Dictionary<string, string> filters, CancellationToken cancellationToken)
    {
        // "Combat Pet, Void Conqueror Skin" or "Celestial Necron's Helmet Skin"
        var pet = TooltipFilters.ParsePet(title)?.Name;
        var filter = pet == null ? "Skin" : "PetSkin";
        var line = lines.SelectMany(l => l.Runs).Select(r => Regex.Match(r.Text, pet == null ? "^(.+) Skin$" : "^[A-Za-z]+ [A-Za-z]+, (.+) Skin$"))
            .FirstOrDefault(m => m.Success);
        if (line == null || !options.ContainsKey(filter))
            return;
        const string petPrefix = "PET_SKIN_";
        var name = $"{line.Groups[1].Value}{(pet == null ? "" : " " + pet)} Skin";
        filters[filter] = "Any";
        try
        {
            var found = TextMatch.Best(name, (await SearchItems(name, cancellationToken)).Where(i => pet == null || i.Id.StartsWith(petPrefix, StringComparison.Ordinal)), i => i.Name);
            if (found != null)
                filters[filter] = pet == null ? found.Id : found.Id[petPrefix.Length..];
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(e, "Could not find the skin {name}", name);
        }
    }

    /// <returns>Empty if the item has none or they could not be loaded</returns>
    private async Task<IReadOnlyList<ItemSlot>> GetSlots(string tag, CancellationToken cancellationToken)
    {
        try
        {
            if (slotCache is not { } cached || DateTime.UtcNow - cached.LoadedAt > SlotCacheTime)
                slotCache = cached = new((await Get<ItemDefinitions>(ItemDefinitionsUrl, cancellationToken)).Items.Where(i => i.GemstoneSlots != null)
                    .ToDictionary(i => i.Id, i => i.GemstoneSlots!.Select((slot, index) => new ItemSlot(
                        $"{slot.SlotType}_{i.GemstoneSlots!.Take(index).Count(s => s.SlotType == slot.SlotType)}", slot.Costs?.Count > 0)).ToList()), DateTime.UtcNow);
            return cached.Slots.GetValueOrDefault(tag) ?? [];
        }
        // the slots are guessed from the filters instead
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(e, "Could not load the gemstone slots");
            return [];
        }
    }

    private async Task<AuctionPage?> FindAuctions(string tag, IEnumerable<KeyValuePair<string, string>> filters, CancellationToken cancellationToken)
    {
        try
        {
            return await Get<AuctionPage>($"{apiUrl}/api/auctions/active/filter?{Query(tag, filters)}&orderBy=LOWEST_PRICE&pageSize=3", cancellationToken);
        }
        catch (HttpRequestException e)
        {
            // the link works without the preview
            logger.LogWarning(e, "Could not load auctions of {tag} for a screenshot", tag);
            return null;
        }
    }

    private async Task<Lowball?> GetLowball(TooltipItem item, string? rarity, Dictionary<string, string> filters,
        IReadOnlyList<string>? unlockedSlots, string userId, CancellationToken cancellationToken)
    {
        // each of them can double the price
        if (filters.GetValueOrDefault("Stars") == StarReader.UnknownMasterStars)
            return null;
        try
        {
            var settingsTask = GetLowballSettings(userId, cancellationToken);
            var response = await httpClients.CreateClient(HttpClientName).PostAsJsonAsync($"{apiUrl}/api/price/nbt",
                new { jsonNbt = new { slots = new[] { ItemData.Create(item.Tag, rarity, filters, unlockedSlots) } } }, cancellationToken);
            var settings = await settingsTask;
            var price = (await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<List<PriceEstimate?>>(cancellationToken))?.FirstOrDefault();
            return price == null ? null : Lowball.Create(price, settings ?? new(), settings != null);
        }
        // the search works without it
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(e, "Could not load the price of {tag} for a screenshot", item.Tag);
            return null;
        }
    }

    /// <returns>null if they could not be loaded</returns>
    private async Task<LowballSettings?> GetLowballSettings(string userId, CancellationToken cancellationToken)
    {
        try
        {
            return LowballSettings.Parse(await httpClients.CreateClient(HttpClientName)
                .GetStringAsync($"{settingsUrl}/Settings/{Uri.EscapeDataString(userId)}/description", cancellationToken));
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(e, "Could not load the lowball settings of a user");
            return null;
        }
    }

    /// <returns>null if they could not be loaded</returns>
    private async Task<Dictionary<string, long>?> GetPrices(CancellationToken cancellationToken)
    {
        try
        {
            if (priceCache is not { } cached || DateTime.UtcNow - cached.LoadedAt > PriceCacheTime)
                priceCache = cached = new(await Get<Dictionary<string, long>>($"{apiUrl}/api/prices/neu", cancellationToken), DateTime.UtcNow);
            return cached.Prices;
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            // only decides which filters are the most valuable
            logger.LogWarning(e, "Could not load prices for the filters of a screenshot");
            return null;
        }
    }

    private async Task<Rgb?[]?> GetGemIcon(string quality, string type, CancellationToken cancellationToken)
    {
        var name = $"{quality}_{type}_GEM";
        if (gemIcons.TryGetValue(name, out var known))
            return known;
        try
        {
            var data = await httpClients.CreateClient(HttpClientName).GetByteArrayAsync($"{Website}/static/icon/{name}", cancellationToken);
            using var icon = SKBitmap.Decode(data);
            if (icon == null || icon.Width != GemReader.IconSize || icon.Height != GemReader.IconSize)
                return null;
            return gemIcons[name] = Enumerable.Range(0, icon.Width * icon.Height).Select(i => icon.GetPixel(i % icon.Width, i / icon.Width))
                .Select(p => p.Alpha < 128 ? (Rgb?)null : new Rgb(p.Red, p.Green, p.Blue)).ToArray();
        }
        // a slow or broken icon should not break the search, the number of gems is used instead
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(e, "Could not load the icon {name}", name);
            return null;
        }
    }

    private async Task<T> Get<T>(string url, CancellationToken cancellationToken)
        => await httpClients.CreateClient(HttpClientName).GetFromJsonAsync<T>(url, cancellationToken)
            ?? throw new HttpRequestException($"Empty response from {new Uri(url).AbsolutePath}");

    private static string Query(string tag, IEnumerable<KeyValuePair<string, string>> filters)
        => string.Join('&', filters.Prepend(new("tags", tag)).Select(f => $"{Uri.EscapeDataString(f.Key)}={Uri.EscapeDataString(f.Value)}"));

    /// <summary>Link to the auction search with everything filled in</summary>
    internal static string SearchUrl(string tag, IEnumerable<KeyValuePair<string, string>> filters) => $"{Website}/auctions?{Query(tag, filters)}";
}
