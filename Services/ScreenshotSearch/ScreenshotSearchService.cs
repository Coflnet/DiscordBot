using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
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
    IReadOnlyList<FilterNames.Entry> Shown, int HiddenCount, int? TotalCount, IReadOnlyList<ScreenshotSearchService.Auction> Cheapest, bool MatchesShown = false, Lowball? Lowball = null,
    bool FiltersUnavailable = false, bool CountIsLowerBound = false, bool ColorUnreadable = false, bool FromMessage = false)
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
    private readonly SemaphoreSlim recognition = new(1, 1);

    internal sealed record Auction(string Uuid, string ItemName, long StartingBid, bool Bin);
    private sealed record ItemDetails(string? Tier);
    private sealed record ItemDefinitions(List<ItemDefinition> Items);
    private sealed record ItemDefinition(string Id, [property: JsonPropertyName("gemstone_slots")] List<SlotDefinition>? GemstoneSlots);
    private sealed record SlotDefinition([property: JsonPropertyName("slot_type")] string SlotType, List<object>? Costs);
    private sealed record FilterOption(string Name, List<string> Options);
    private sealed record AuctionPage(List<Auction> Items, int TotalCount, bool FromStore = true);

    private readonly IHttpClientFactory httpClients;
    private readonly string apiUrl;
    private readonly string? settingsUrl;
    private readonly ILogger<ScreenshotSearchService> logger;
    private readonly IMemoryCache cache;
    private const string ItemDefinitionsUrl = "https://api.hypixel.net/v2/resources/skyblock/items";
    private ItemCatalog? catalog;
    private DateTime refreshCatalog;

    public ScreenshotSearchService(IHttpClientFactory httpClients, IConfiguration configuration, ILogger<ScreenshotSearchService> logger, IMemoryCache cache)
    {
        this.httpClients = httpClients;
        this.logger = logger;
        this.cache = cache;
        apiUrl = configuration["API_BASE_URL"]!.TrimEnd('/');
        settingsUrl = configuration["SETTINGS_BASE_URL"]?.TrimEnd('/');
    }

    /// <param name="data">The image</param>
    /// <param name="userId">Whose lowball settings to use</param>
    /// <param name="settings">Which filters are the most valuable ones</param>
    /// <param name="cancellationToken">Stops the search</param>
    /// <param name="description">Message text or image caption</param>
    /// <returns>null if there is no known item</returns>
    internal async Task<ScreenshotSearchResult?> Search(byte[] data, string userId, ScreenshotSearchSettings settings, CancellationToken cancellationToken, string? description = null)
    {
        await recognition.WaitAsync(cancellationToken);
        try
        {
            return await SearchOne(data, userId, settings, cancellationToken, description);
        }
        finally
        {
            recognition.Release();
        }
    }

    private async Task<ScreenshotSearchResult?> SearchOne(byte[] data, string userId, ScreenshotSearchSettings settings, CancellationToken cancellationToken, string? description)
    {
        var (image, lines, websiteStars) = await Task.Run<(TooltipImage?, List<TooltipReader.Line>, string?)>(() =>
        {
            if (data.Length == 0 || Pixels.Load(data) is not { } pixels)
                return (null, [], null);
            if (SkyCryptReader.Read(pixels, cancellationToken) is { } tooltip)
                return (null, tooltip.Lines, tooltip.Stars);
            var image = TooltipImage.FromPixels(pixels.Data, pixels.Width, pixels.Height, cancellationToken);
            return (image, TooltipReader.Read(image, cancellationToken), null);
        }, cancellationToken);

        var fromMessage = data.Length == 0;
        description ??= "";
        if (fromMessage ? string.IsNullOrWhiteSpace(description) : lines.Count == 0)
            return null;
        if (catalog == null || DateTime.UtcNow >= refreshCatalog)
        {
            var entries = await Optional(() => Get<List<ItemCatalog.Entry>>($"{apiUrl}/api/items", cancellationToken), cancellationToken);
            if (entries is { Count: > 0 })
                catalog = new(entries);
            refreshCatalog = DateTime.UtcNow.AddMinutes(entries is { Count: > 0 } ? 60 : 1);
            if (catalog == null)
                throw new HttpRequestException("Item catalogue unavailable");
        }
        var (colorSeen, color) = UpgradeReader.ReadColor(lines, image);
        (TooltipItem Item, string Title)? match = null;
        var stars = websiteStars;
        if (fromMessage)
        {
            match = catalog.FindDescription(description);
            var codes = Regex.Matches(description, @"#([0-9a-fA-F]{6})\b").Select(m => m.Groups[1].Value.ToUpperInvariant()).Distinct().ToList();
            color = codes.Count == 1 ? codes[0] : null;
            colorSeen = codes.Count > 0;
        }
        else
        {
            foreach (var (name, run) in TooltipFilters.NameCandidates(lines))
            {
                if (catalog.FindItem(name, TooltipFilters.IsFragged(run, UpgradeReader.IsDyed(lines))) is not { } found)
                    continue;
                match = (found, name);
                if (image != null)
                    stars = StarReader.Read(run, image);
                break;
            }
        }
        if (match == null)
            return null;
        var (item, title) = match.Value;
        // A caption can warn of an exotic even if its color line is missing. Never copy a code between attachments.
        var colorUnreadable = color == null && (colorSeen || Regex.IsMatch(description, @"\b(dyed|glitched|exotic)\b", RegexOptions.IgnoreCase));
        var tag = Uri.EscapeDataString(item.Tag);
        var optionsUrl = $"{apiUrl}/api/filter/options?itemTag={tag}";
        var optionsTask = Cached(optionsUrl, TimeSpan.FromHours(1), async () =>
            (await Get<List<FilterOption>>(optionsUrl, cancellationToken)).ToDictionary(o => o.Name, o => o.Options), cancellationToken);
        var slots = GemSlots.None;
        if (!fromMessage)
        {
            var detailsTask = CachedGet<ItemDetails>($"{apiUrl}/api/item/{tag}/details", TimeSpan.FromHours(1), cancellationToken);
            using var icons = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            icons.CancelAfter(TimeSpan.FromSeconds(4));
            slots = await GemReader.Read(lines, image, (quality, type) => GetGemIcon(quality, type, icons.Token, cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
            if (slots.Count > 0)
                item = item with { Slots = await GetSlots(item.Tag, cancellationToken) };
            item = item with { Tier = (await detailsTask)?.Tier };
        }
        var options = await optionsTask ?? [];
        var filtersUnavailable = options.Count == 0;
        if (filtersUnavailable && color == null)
            return new(title, item, new Dictionary<string, string>(), [], 0, null, [], FiltersUnavailable: true, ColorUnreadable: colorUnreadable, FromMessage: fromMessage);
        var filters = fromMessage || filtersUnavailable ? new Dictionary<string, string>()
            : TooltipFilters.Create(item, title, lines, slots, stars, options);
        if (color != null)
            filters["Color"] = color;
        if (!fromMessage)
            AddSkin(catalog, title, lines, options, filters);
        else
            catalog.AddDescriptionFilters(description, item, options, filters);
        var auctionsTask = colorUnreadable ? Task.FromResult<AuctionPage?>(null) : FindAuctions(item.Tag, filters, cancellationToken);
        var lowballTask = fromMessage || colorUnreadable || filtersUnavailable ? Task.FromResult<Lowball?>(null)
            : GetLowball(item, TooltipFilters.Rarity(title, lines) ?? item.Tier, filters, slots, userId, cancellationToken);
        var prices = await CachedGet<Dictionary<string, long>>($"{apiUrl}/api/prices/neu", TimeSpan.FromMinutes(10), cancellationToken);
        var all = FilterNames.Describe(filters, prices ?? []);
        var shown = prices == null ? all.Take(settings.MaxFilters).ToList() : FilterNames.MostValuable(all, settings.MinCraftCost, settings.MaxFilters);
        var auctions = await auctionsTask;
        var matchesShown = auctions?.TotalCount == 0 && shown.Count > 0 && shown.Count < all.Count;
        if (matchesShown)
            auctions = await FindAuctions(item.Tag, shown.SelectMany(f => f.Filters), cancellationToken);
        return new(title, item, filters, shown, all.Count - shown.Count, auctions?.TotalCount, auctions?.Items ?? [], matchesShown,
            await lowballTask, FiltersUnavailable: filtersUnavailable, CountIsLowerBound: auctions is { FromStore: false, Items.Count: 3 }, ColorUnreadable: colorUnreadable, FromMessage: fromMessage);
    }

    /// <summary>The tooltip only has the name of the skin, the filter needs its id</summary>
    private static void AddSkin(ItemCatalog catalog, string title, List<TooltipReader.Line> lines, Dictionary<string, List<string>> options,
        Dictionary<string, string> filters)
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
        var id = catalog.FindSkin(name, pet != null);
        filters[filter] = id == null ? "Any" : pet == null ? id : id[petPrefix.Length..];
    }

    private async Task<IReadOnlyList<ItemSlot>> GetSlots(string tag, CancellationToken cancellationToken)
    {
        var slots = await Cached(ItemDefinitionsUrl, TimeSpan.FromDays(1), async () =>
            (await Get<ItemDefinitions>(ItemDefinitionsUrl, cancellationToken)).Items.Where(i => i.GemstoneSlots != null)
                .ToDictionary(i => i.Id, i => i.GemstoneSlots!.Select((slot, index) => new ItemSlot(
                    $"{slot.SlotType}_{i.GemstoneSlots!.Take(index).Count(s => s.SlotType == slot.SlotType)}", slot.Costs?.Count > 0)).ToList()), cancellationToken);
        return slots?.GetValueOrDefault(tag) ?? [];
    }

    private Task<AuctionPage?> FindAuctions(string tag, IEnumerable<KeyValuePair<string, string>> filters, CancellationToken cancellationToken)
        => Optional(async () =>
        {
            var page = await Get<AuctionPage>($"{apiUrl}/api/auctions/active/filter?{Query(tag, filters)}&orderBy=LOWEST_PRICE&pageSize=3", cancellationToken);
            if (page.Items == null || page.Items.Any(a => !a.Bin || a.ItemName == null || a.Uuid == null))
                throw new HttpRequestException("Invalid BIN preview");
            return page;
        }, cancellationToken);

    private async Task<Lowball?> GetLowball(TooltipItem item, string? rarity, Dictionary<string, string> filters,
        GemSlots slots, string userId, CancellationToken cancellationToken)
    {
        // A broad search filter can still be useful when the exact upgrade cannot be priced.
        if (filters.GetValueOrDefault("Stars") == StarReader.UnknownMasterStars || filters.ContainsValue("Any")
            || slots.Gems.Any(g => g.Type == null) || slots.Gems.Count() > filters.Keys.Count(k => k.EndsWith("Gem", StringComparison.Ordinal)))
            return null;
        try
        {
            var settingsTask = GetLowballSettings(userId, cancellationToken);
            using var response = await httpClients.CreateClient(HttpClientName).PostAsJsonAsync($"{apiUrl}/api/price/nbt",
                new { jsonNbt = new { slots = new[] { ItemData.Create(item.Tag, rarity, filters, TooltipFilters.UnlockedSlots(item, slots)) } } }, cancellationToken);
            var settings = await settingsTask;
            var price = (await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<List<PriceEstimate?>>(cancellationToken))?.FirstOrDefault();
            return price == null ? null : Lowball.Create(price, settings ?? new(), settings != null, filters.GetValueOrDefault("Color"));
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

    private Task<Rgb?[]?> GetGemIcon(string quality, string type, CancellationToken budget, CancellationToken cancellationToken)
    {
        var url = $"{Website}/static/icon/{quality}_{type}_GEM";
        return Cached(url, TimeSpan.FromDays(1), async () =>
        {
            var data = await httpClients.CreateClient(HttpClientName).GetByteArrayAsync(url, budget);
            using var icon = SKBitmap.Decode(data);
            if (icon == null || icon.Width != GemReader.IconSize || icon.Height != GemReader.IconSize)
                throw new InvalidDataException("Invalid gemstone icon");
            return Enumerable.Range(0, icon.Width * icon.Height).Select(i => icon.GetPixel(i % icon.Width, i / icon.Width))
                .Select(p => p.Alpha < 128 ? (Rgb?)null : new Rgb(p.Red, p.Green, p.Blue)).ToArray();
        }, cancellationToken);
    }

    private Task<T?> CachedGet<T>(string url, TimeSpan lifetime, CancellationToken token) where T : class
        => Cached(url, lifetime, () => Get<T>(url, token), token);

    private Task<T?> Cached<T>(string url, TimeSpan lifetime, Func<Task<T>> load, CancellationToken token) where T : class
        => cache.GetOrCreateAsync(url, async entry =>
        {
            var value = await Optional(load, token);
            entry.AbsoluteExpirationRelativeToNow = value == null ? TimeSpan.FromMinutes(1) : lifetime;
            return value;
        });

    private async Task<T?> Optional<T>(Func<Task<T>> load, CancellationToken token) where T : class
    {
        try
        {
            return await load();
        }
        catch (Exception e) when (!token.IsCancellationRequested)
        {
            logger.LogWarning(e, "Could not load {Type} for screenshot search", typeof(T).Name);
            return null;
        }
    }

    private async Task<T> Get<T>(string url, CancellationToken cancellationToken)
        => await httpClients.CreateClient(HttpClientName).GetFromJsonAsync<T>(url, cancellationToken)
            ?? throw new HttpRequestException($"Empty response from {new Uri(url).AbsolutePath}");

    private static string Query(string tag, IEnumerable<KeyValuePair<string, string>> filters)
        => string.Join('&', filters.Append(new("Bin", "true")).Prepend(new("tags", tag)).Select(f => $"{Uri.EscapeDataString(f.Key)}={Uri.EscapeDataString(f.Value)}"));

    /// <summary>Link to the auction search with everything filled in</summary>
    internal static string SearchUrl(string tag, IEnumerable<KeyValuePair<string, string>> filters) => $"{Website}/auctions?{Query(tag, filters)}";
}
