using System.Globalization;
using System.Text;
using System.Text.Json;
using Coflnet.DiscordBot.ScreenshotSearch;
using Discord;
using Discord.Interactions;

namespace Coflnet.Discord;

/// <summary>Right click on a message with a screenshot of an item to search for the same item on the auction house</summary>
public class ScreenshotSearchCommand : InteractionModuleBase
{
    // Discord does not accept longer links on buttons
    private const int MaxButtonUrlLength = 512;
    private const string ReportDetection = "[Report a wrong detection](https://github.com/Coflnet/DiscordBot/issues/new) "
        + "with the cropped tooltip and what I missed. Hide private chat first.";
    private static readonly SemaphoreSlim SettingsGate = new(1, 1);

    private readonly ScreenshotSearchService search;
    private readonly IssueEvidenceService images;
    private readonly Persistence persistence;
    private readonly UserInfoUpdater userInfoUpdater;

    public ScreenshotSearchCommand(ScreenshotSearchService search, IssueEvidenceService images, Persistence persistence, UserInfoUpdater userInfoUpdater)
    {
        this.search = search;
        this.images = images;
        this.persistence = persistence;
        this.userInfoUpdater = userInfoUpdater;
    }

    [MessageCommand("Search item on auctions")]
    [IntegrationType(ApplicationIntegrationType.GuildInstall, ApplicationIntegrationType.UserInstall)]
    [CommandContextType(InteractionContextType.PrivateChannel, InteractionContextType.BotDm, InteractionContextType.Guild)]
    public async Task SearchScreenshot(IMessage message)
    {
        await DeferAsync(ephemeral: true);
        var account = await persistence.GetDiscordAccountInfo(Context.User.Id);
        if (string.IsNullOrEmpty(account?.UserId))
        {
            await FollowupAsync("This needs premium. Please run `/update-mc-user` first to link your account.", ephemeral: true);
            return;
        }
        if (account.ExpiresAt < DateTime.UtcNow)
            await userInfoUpdater.UpdatePremiumTierAndSave(account);
        if (account.AccountTier < AccountTier.PREMIUM)
        {
            await FollowupAsync($"Searching with a screenshot needs premium, you can get it on {ScreenshotSearchService.Website}/premium", ephemeral: true);
            return;
        }

        var url = FindImage(message);
        if (url == null)
        {
            await FollowupAsync("There is no png, jpg or webp image attached to this message.", ephemeral: true);
            return;
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        ScreenshotSearchResult? result;
        try
        {
            if (await images.DownloadIssueImage(url, timeout.Token) is not { } image)
            {
                await FollowupAsync("The image could not be loaded. Try uploading it again.", ephemeral: true);
                return;
            }
            result = await search.Search(image.Data, account.UserId, ScreenshotSearchSettings.Load(account), timeout.Token);
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or JsonException or IOException)
        {
            await FollowupAsync("The screenshot search could not finish. Please try again.", ephemeral: true);
            return;
        }
        if (result == null)
        {
            await FollowupAsync("Could not find an item on this image. Try an original screenshot with the whole item description. "
                + $"Cropping it to the description can help.\n\n{ReportDetection}", ephemeral: true);
            return;
        }
        var embed = CreateEmbed(result);
        var buttons = CreateButtons(result);
        var otherFilters = OtherFilters(result);
        var details = otherFilters.Count == 0 ? null : "Other recognized filters · " + Format.Spoiler(string.Join(", ", otherFilters.Select(EscapeText)));
        if (details?.Length > DiscordConfig.MaxMessageSize)
        {
            using var file = new MemoryStream(Encoding.UTF8.GetBytes(string.Join('\n', otherFilters)));
            await FollowupWithFileAsync(file, "other-recognized-filters.txt", embed: embed, components: buttons, ephemeral: true);
            return;
        }
        await FollowupAsync(text: details, embed: embed, components: buttons, allowedMentions: AllowedMentions.None, ephemeral: true);
    }

    [SlashCommand("screenshot-search-settings", "Choose which filters of a screenshot search count as valuable")]
    [IntegrationType(ApplicationIntegrationType.GuildInstall, ApplicationIntegrationType.UserInstall)]
    [CommandContextType(InteractionContextType.PrivateChannel, InteractionContextType.BotDm, InteractionContextType.Guild)]
    public async Task UpdateSettings(
        [Summary("min-craft-cost", "Ignore everything that adds this many coins or less, default 0")] [MinValue(0)] long? minCraftCost = null,
        [Summary("max-filters", "How many filters to use at most, default 12")] [MinValue(1)] [MaxValue(ScreenshotSearchSettings.HighestMaxFilters)] int? maxFilters = null)
    {
        await DeferAsync(ephemeral: true);
        ScreenshotSearchSettings? settings = null;
        await SettingsGate.WaitAsync();
        try
        {
            var account = await persistence.GetDiscordAccountInfo(Context.User.Id);
            if (!string.IsNullOrEmpty(account?.UserId))
            {
                settings = ScreenshotSearchSettings.Load(account);
                if (minCraftCost != null || maxFilters != null)
                {
                    settings = new(minCraftCost ?? settings.MinCraftCost, maxFilters ?? settings.MaxFilters);
                    await persistence.PatchDiscordAccountAttributes(Context.User.Id, settings.ToAttributes());
                }
            }
        }
        finally
        {
            SettingsGate.Release();
        }
        if (settings == null)
        {
            await FollowupAsync("Please run `/update-mc-user` first to link your account.", ephemeral: true);
            return;
        }
        await FollowupAsync($"Screenshot searches show up to **{settings.MaxFilters}** filters that add more than "
            + $"**{settings.MinCraftCost.ToString("N0", CultureInfo.InvariantCulture)}** coins. Filters without a known price, like stars, always count.", ephemeral: true);
    }

    internal static string? FindImage(IMessage message)
        => message.Attachments.Concat((message as IUserMessage)?.ForwardedMessages?.SelectMany(f => f.Message.Attachments) ?? [])
            .FirstOrDefault(a => a.ContentType is "image/png" or "image/jpeg" or "image/webp" && GithubCommands.IsPublicIssueImage(a.Size, a.ContentType, a.Url))?.Url;

    internal static Embed CreateEmbed(ScreenshotSearchResult result)
    {
        var title = string.IsNullOrEmpty(result.Title) ? "" : $"Read from the screenshot · {EscapeText(Shorten(result.Title, 160))}\n\n";
        var filters = result.FiltersUnavailable ? "Could not load filters. The search link shows all BIN listings for this item."
            : result.Filters.Count == 0 ? "No filters recognized."
            : result.Shown.Count == 0 ? "No recognized filters met your value settings."
            : string.Join('\n', result.Shown.Select(f => $"- {EscapeText(f.Text)}"));
        filters = Shorten(filters, 1900);
        if (result.HiddenCount > 0)
            filters += $"\n-# {result.HiddenCount} more recognized filters are included in the full search.";
        var lowball = result.Lowball != null ? Describe(result.Lowball) + "\n\n"
            : result.Filters.GetValueOrDefault("Stars") == StarReader.UnknownMasterStars
                ? "No lowball price, the master star number could not be read. Try a screenshot with GUI scale 2 or higher.\n\n" : "";
        var countPrefix = result.CountIsLowerBound ? "at least " : "";
        var auctions = result.TotalCount switch
        {
            null when result.FiltersUnavailable => "",
            null => "The BIN auctions could not be loaded. Open the search to try again.",
            0 when result.Filters.Count == 0 => "There is no active BIN auction for this item.",
            0 => "No active BIN auction matches all filters. Try removing some on the website.",
            var count => (result.MatchesShown ? $"No active BIN auction matches all filters. **{countPrefix}{count}** match" + (count == 1 ? "es" : "") + " the most valuable filters" : $"**{countPrefix}{count}** active BIN auction{(count == 1 ? "" : "s")}")
                + ". Cheapest listings:\n" + string.Join('\n', result.Cheapest.Select(a =>
                $"[{a.StartingBid.ToString("N0", CultureInfo.InvariantCulture)} coins]({ScreenshotSearchService.Website}/auction/{a.Uuid}) {EscapeText(Shorten(a.ItemName, 100))}"))
        };
        return new EmbedBuilder()
            .WithTitle(Shorten(result.Item.Name, EmbedBuilder.MaxTitleLength))
            .WithUrl(result.Url)
            .WithDescription($"{title}{filters}\n\n{lowball}{auctions}\n\n{ReportDetection}")
            .WithColor(Color.Green)
            .Build();
    }

    internal static IReadOnlyList<string> OtherFilters(ScreenshotSearchResult result)
    {
        if (result.HiddenCount == 0)
            return [];
        var shown = result.Shown.SelectMany(f => f.Filters).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        return FilterNames.Describe(result.Filters, new Dictionary<string, long>())
            .Where(f => !f.Filters.All(p => shown.Contains(p.Key))).Select(f => f.Text).ToList();
    }

    private static string EscapeText(string text) => Format.Sanitize(text.ReplaceLineEndings(" ")).Replace("@", "@\u200B");

    private static string Shorten(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    private static string Describe(Lowball lowball)
    {
        var settings = lowball.Settings;
        var text = $"Lowball for **{FormatCoins(lowball.Price)}** coins";
        if (!settings.LowballHideWorstCase && lowball.WorstCase < lowball.Price)
            text += $" (worst case {FormatCoins(lowball.WorstCase)})";
        if (!settings.LowballHideBreakdown)
            text += "\n-# " + string.Join(", ", new[] { ("median", lowball.Median), ("lowest BIN", lowball.Lbin) }.Where(p => p.Item2.Value > 0)
                    .Select(p => $"{p.Item1} {FormatCoins(p.Item2.Value)} - {p.Item2.Undercut}%"))
                + $", {lowball.Volume.ToString("0.#", CultureInfo.InvariantCulture)} sales per day{(lowball.Exact ? "" : ", estimated from similar items")}";
        if (!lowball.SettingsLoaded)
            text += "\n-# Your lowball settings could not be loaded, this uses the default ones";
        else if (settings.LowballMedUndercut == 0)
            text += "\n-# Change your undercut ingame with `/cofl set medUndercut 10` and `/cofl set lbinUndercut 10`";
        return text;
    }

    private static string FormatCoins(long coins) => coins switch
    {
        >= 1_000_000_000 => (coins / 1e9).ToString("0.##", CultureInfo.InvariantCulture) + "B",
        >= 1_000_000 => (coins / 1e6).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        >= 1_000 => (coins / 1e3).ToString("0.#", CultureInfo.InvariantCulture) + "K",
        _ => coins.ToString(CultureInfo.InvariantCulture)
    };

    internal static MessageComponent CreateButtons(ScreenshotSearchResult result)
    {
        var buttons = new ComponentBuilder();
        // the title of the embed has the same link
        if (result.Url.Length <= MaxButtonUrlLength)
            buttons.WithButton("Open search", style: ButtonStyle.Link, url: result.Url);
        if (result.Shown.Count > 0 && result.HiddenCount > 0 && result.MostValuableUrl.Length <= MaxButtonUrlLength)
            buttons.WithButton("Most valuable filters", style: ButtonStyle.Link, url: result.MostValuableUrl);
        if (result.Filters.Count > 0)
            buttons.WithButton("Without filters", style: ButtonStyle.Link, url: ScreenshotSearchService.SearchUrl(result.Item.Tag, []));
        return buttons.Build();
    }
}
