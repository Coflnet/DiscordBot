using System.Globalization;
using Coflnet.DiscordBot.ScreenshotSearch;
using Discord;
using Discord.Interactions;

namespace Coflnet.Discord;

/// <summary>Right click on a message with a screenshot of an item to search for the same item on the auction house</summary>
public class ScreenshotSearchCommand : InteractionModuleBase
{
    // Discord does not accept longer links on buttons
    private const int MaxButtonUrlLength = 512;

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
        if (await images.DownloadIssueImage(url, timeout.Token) is not { } image)
        {
            await FollowupAsync("The image could not be loaded.", ephemeral: true);
            return;
        }
        if (await search.Search(image.Data, account.UserId, ScreenshotSearchSettings.Load(account), timeout.Token) is not { } result)
        {
            await FollowupAsync("Could not find an item on this image. It needs to be an original screenshot (no photo, not resized) "
                + "with the whole description of the item. Cropping it to the description can help.", ephemeral: true);
            return;
        }
        await FollowupAsync(embed: CreateEmbed(result), components: CreateButtons(result), ephemeral: true);
    }

    [SlashCommand("screenshot-search-settings", "Choose which filters of a screenshot search count as valuable")]
    [IntegrationType(ApplicationIntegrationType.GuildInstall, ApplicationIntegrationType.UserInstall)]
    [CommandContextType(InteractionContextType.PrivateChannel, InteractionContextType.BotDm, InteractionContextType.Guild)]
    public async Task UpdateSettings(
        [Summary("min-craft-cost", "Ignore everything that adds this many coins or less, default 0")] [MinValue(0)] long? minCraftCost = null,
        [Summary("max-filters", "How many filters to use at most, default 12")] [MinValue(1)] [MaxValue(ScreenshotSearchSettings.HighestMaxFilters)] int? maxFilters = null)
    {
        await DeferAsync(ephemeral: true);
        var account = await persistence.GetDiscordAccountInfo(Context.User.Id);
        if (string.IsNullOrEmpty(account?.UserId))
        {
            await FollowupAsync("Please run `/update-mc-user` first to link your account.", ephemeral: true);
            return;
        }
        var settings = ScreenshotSearchSettings.Load(account);
        if (minCraftCost != null || maxFilters != null)
        {
            settings = new(minCraftCost ?? settings.MinCraftCost, maxFilters ?? settings.MaxFilters);
            settings.Store(account);
            await persistence.SaveDiscordAccountInfo(account);
        }
        await FollowupAsync($"Screenshot searches show up to **{settings.MaxFilters}** filters that add more than "
            + $"**{settings.MinCraftCost.ToString("N0", CultureInfo.InvariantCulture)}** coins. Filters without a known price, like stars, always count.", ephemeral: true);
    }

    internal static string? FindImage(IMessage message)
        => message.Attachments.Concat((message as IUserMessage)?.ForwardedMessages?.SelectMany(f => f.Message.Attachments) ?? [])
            .FirstOrDefault(a => a.ContentType is "image/png" or "image/jpeg" or "image/webp" && GithubCommands.IsPublicIssueImage(a.Size, a.ContentType, a.Url))?.Url;

    internal static Embed CreateEmbed(ScreenshotSearchResult result)
    {
        var filters = result.Filters.Count == 0 ? "No filters found, searching for all of them."
            : string.Join('\n', result.Shown.Select(f => $"- {f.Text}").Concat(result.HiddenCount == 0 ? [] :
                [$"-# {(result.Shown.Count > 0 ? "and " : "")}{result.HiddenCount} less valuable, the search in the title includes them too"]));
        var lowball = result.Lowball != null ? Describe(result.Lowball) + "\n\n"
            : result.Filters.GetValueOrDefault("Stars") == StarReader.UnknownMasterStars
                ? "No lowball price, the master star number could not be read. Try a screenshot with GUI scale 2 or higher.\n\n" : "";
        var auctions = result.TotalCount switch
        {
            null => "The auctions could not be loaded, the link still works.",
            0 when result.Filters.Count == 0 => "There is no active auction for this item.",
            0 => "No active auction matches all filters, remove some of them on the website.",
            var count => (result.MatchesShown ? $"No active auction matches all filters, **{count}** match" + (count == 1 ? "es" : "") + " the filters above" : $"**{count}** active")
                + ", the cheapest:\n" + string.Join('\n', result.Cheapest.Select(a =>
                $"[{a.Price.ToString("N0", CultureInfo.InvariantCulture)} coins]({ScreenshotSearchService.Website}/auction/{a.Uuid}) {Format.Sanitize(a.ItemName)}"))
        };
        return new EmbedBuilder()
            .WithTitle(result.Item.Name)
            .WithUrl(result.Url)
            .WithDescription($"{filters}\n\n{lowball}{auctions}")
            .WithFooter("Read from the screenshot, check the filters before you buy")
            .WithColor(Color.Green)
            .Build();
    }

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
