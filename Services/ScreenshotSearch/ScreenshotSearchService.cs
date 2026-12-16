using System.Collections.Concurrent;
using StbImageSharp;

namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <param name="Title">The name as written on the tooltip</param>
/// <param name="Item">The item it belongs to</param>
/// <param name="Filters">Recognized filters, keys and values as used by the auction search</param>
/// <param name="Shown">Readable filters, only the most valuable ones if there are many</param>
/// <param name="HiddenCount">How many filters are not in <paramref name="Shown"/></param>
/// <param name="TotalCount">Active auctions matching all filters, null if it could not be loaded</param>
/// <param name="Cheapest">The cheapest of them</param>
internal sealed record ScreenshotSearchResult(string Title, TooltipItem Item, IReadOnlyDictionary<string, string> Filters,
    IReadOnlyList<FilterNames.Entry> Shown, int HiddenCount, int? TotalCount, IReadOnlyList<ScreenshotSearchService.Auction> Cheapest);

/// <summary>Turns a screenshot of an item into an auction search</summary>
public sealed class ScreenshotSearchService
{
    internal const string HttpClientName = "screenshot-search";
    internal const string Website = "https://sky.coflnet.com";
    private const int MaxReforgeWords = 2;
    private const int MaxShownFilters = 12;

    internal sealed record Auction(string Uuid, string ItemName, long StartingBid, long HighestBidAmount, bool Bin)
    {
        internal long Price => Math.Max(StartingBid, HighestBidAmount);
    }
    private sealed record SearchItem(string Name, string Id, string Type, string? Tier);
    private sealed record FilterOption(string Name, List<string> Options);
    private sealed record AuctionPage(List<Auction> Items, int TotalCount);

    private readonly IHttpClientFactory httpClients;
    private readonly string apiUrl;
    private readonly ILogger<ScreenshotSearchService> logger;
    private readonly ConcurrentDictionary<string, Rgb?[]> gemIcons = new();

    public ScreenshotSearchService(IHttpClientFactory httpClients, IConfiguration configuration, ILogger<ScreenshotSearchService> logger)
    {
        this.httpClients = httpClients;
        this.logger = logger;
        apiUrl = configuration["API_BASE_URL"]!.TrimEnd('/');
    }

    /// <returns>null if there is no known item on the image</returns>
    internal async Task<ScreenshotSearchResult?> Search(byte[] data, CancellationToken cancellationToken)
    {
        var (image, lines) = await Task.Run(() =>
        {
            var image = TooltipImage.Load(data);
            return (image, image == null ? [] : TooltipReader.Read(image));
        }, cancellationToken);
        if (image == null)
            return null;

        foreach (var (title, run) in TooltipFilters.NameCandidates(lines))
        {
            var item = await FindItem(title, cancellationToken);
            if (item == null)
                continue;
            var options = (await Get<List<FilterOption>>($"{apiUrl}/api/filter/options?itemTag={Uri.EscapeDataString(item.Tag)}", cancellationToken))
                .ToDictionary(o => o.Name, o => o.Options);
            var slots = await GemReader.Read(lines, image, (quality, type) => GetGemIcon(quality, type, cancellationToken));
            var filters = TooltipFilters.Create(item, title, lines, slots, StarReader.Read(run, image), options);
            var auctions = await FindAuctions(item.Tag, filters, cancellationToken);
            var all = FilterNames.Describe(filters, new Dictionary<string, long>());
            var shown = all.Count <= MaxShownFilters ? all
                : FilterNames.MostValuable(FilterNames.Describe(filters, await GetPrices(cancellationToken)), MaxShownFilters);
            return new(title, item, filters, shown, all.Count - shown.Count, auctions?.TotalCount, auctions?.Items ?? []);
        }
        return null;
    }

    private async Task<TooltipItem?> FindItem(string title, CancellationToken cancellationToken)
    {
        var name = TooltipFilters.ParsePet(title) is { } pet ? pet.Name + " Pet" : title;
        var words = name.Split(' ');
        // the search does not know reforges, so the first words are left out until there is a match
        for (var skip = 0; skip <= Math.Min(MaxReforgeWords, words.Length - 1); skip++)
        {
            var text = string.Join(' ', words[skip..]);
            if (text.Length < 3)
                break;
            var results = await Get<List<SearchItem>>($"{apiUrl}/api/item/search/{Uri.EscapeDataString(text)}", cancellationToken);
            var candidates = results.Where(r => r.Type == "item")
                .Select(r => r with { Name = r.Name.Replace(" - bazaar", "").Replace(" - not on ah", "") })
                .Select(r => (Item: r, Words: r.Name.Split(' ').Length)).Where(c => c.Words <= words.Length - skip)
                .Where(c => TextMatch.Similarity(string.Join(' ', words[^c.Words..]), c.Item.Name) >= 0.85)
                // "Strong Dragon Helmet" is an item itself, so prefer the one covering most of the name
                .OrderByDescending(c => c.Words).ToList();
            if (candidates.Count > 0)
                return new(candidates[0].Item.Name, candidates[0].Item.Id, candidates[0].Item.Tier,
                    string.Join(' ', words[..^candidates[0].Words]));
        }
        return null;
    }

    private async Task<AuctionPage?> FindAuctions(string tag, Dictionary<string, string> filters, CancellationToken cancellationToken)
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

    private async Task<Dictionary<string, long>> GetPrices(CancellationToken cancellationToken)
    {
        try
        {
            return await Get<Dictionary<string, long>>($"{apiUrl}/api/prices/neu", cancellationToken);
        }
        catch (HttpRequestException e)
        {
            // only decides which filters are shown
            logger.LogWarning(e, "Could not load prices for the filters of a screenshot");
            return [];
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
            var icon = ImageResult.FromMemory(data, ColorComponents.RedGreenBlueAlpha);
            if (icon.Width != GemReader.IconSize || icon.Height != GemReader.IconSize)
                return null;
            return gemIcons[name] = Enumerable.Range(0, icon.Width * icon.Height).Select(i => i * 4)
                .Select(i => icon.Data[i + 3] < 128 ? (Rgb?)null : new Rgb(icon.Data[i], icon.Data[i + 1], icon.Data[i + 2])).ToArray();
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
