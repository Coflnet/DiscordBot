using System.Globalization;
using System.Text;
using System.Text.Json;
using Coflnet.DiscordBot.ScreenshotSearch;
using Discord;
using Discord.Interactions;

namespace Coflnet.Discord;

/// <summary>Right click on a message with an item description or screenshot to search for the same item on the auction house</summary>
public class ScreenshotSearchCommand : InteractionModuleBase
{
    // Discord does not accept longer links on buttons
    private const int MaxButtonUrlLength = 512;
    private const int MaxImages = 10;
    private const int DetailedResults = 5;
    private const string ReportDetection = "[Report a wrong detection](https://github.com/Coflnet/DiscordBot/issues/new) "
        + "and tell me what I missed. Hide private chat first.";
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

    [MessageCommand("Search item on auctions", RunMode.Async)]
    [IntegrationType(ApplicationIntegrationType.GuildInstall, ApplicationIntegrationType.UserInstall)]
    [CommandContextType(InteractionContextType.PrivateChannel, InteractionContextType.BotDm, InteractionContextType.Guild)]
    public async Task SearchScreenshot(IMessage message)
    {
        await DeferAsync(ephemeral: true);
        var urls = FindImages(message).Take(MaxImages).ToArray();
        var description = FindDescription(message);
        if (urls.Length == 0 && description == null)
        {
            await ShowError("Attach a PNG, JPG or WebP screenshot or include the item name in the message.");
            return;
        }
        var account = await WaitForPremium(
            () => persistence.GetDiscordAccountInfo(Context.User.Id),
            (info, token) => userInfoUpdater.UpdatePremiumTierAndSave(info, saveNegative: false, cancellationToken: token),
            embed => ModifyOriginalResponseAsync(msg => msg.Embed = embed), TimeSpan.FromMinutes(1));
        if (account == null)
            return;

        var settings = ScreenshotSearchSettings.Load(account);
        var found = 0;
        var extra = new List<Embed>();
        string? failure = null;
        // Try the message text once, only if none of its images matched.
        for (var index = 0; index <= urls.Length; index++)
        {
            var textOnly = index == urls.Length;
            if (textOnly && (found > 0 || description == null))
                break;
            // Keep the entire search within the interaction lifetime after the ten-minute Premium recheck.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(textOnly ? 40 : Math.Min(60, 210 / urls.Length)));
            ScreenshotSearchResult? result;
            try
            {
                byte[] data = [];
                if (!textOnly)
                {
                    if (await images.DownloadIssueImage(urls[index], timeout.Token) is not { } image)
                    {
                        failure = "An image could not be loaded. Try uploading it again.";
                        continue;
                    }
                    data = image.Data;
                }
                result = await search.Search(data, account.UserId, settings, timeout.Token, description);
            }
            catch (Exception e) when (e is OperationCanceledException or HttpRequestException or JsonException or IOException)
            {
                failure = "The item search could not finish. Please try again.";
                continue;
            }

            if (result == null)
                continue;
            var label = textOnly || urls.Length == 1 ? null : $"Image {index + 1} of {urls.Length}";
            // A user-installed bot can send only five followups. Reserve one for any extra matches.
            if (found < DetailedResults)
                await ShowResult(result, original: found == 0, imageLabel: label);
            else
                extra.Add(new EmbedBuilder().WithTitle(Shorten(result.Item.Name, EmbedBuilder.MaxTitleLength))
                    .WithUrl(result.Url).WithFooter(label)
                    .WithDescription(result.ColorUnreadable ? "Color unreadable" : result.Filters.TryGetValue("Color", out var hex) ? $"Color #{hex}" : null)
                    .WithColor(result.ColorUnreadable ? Color.Orange : Color.Green).Build());
            found++;
        }

        if (extra.Count > 0)
            await FollowupAsync(embeds: extra.ToArray(), ephemeral: true, allowedMentions: AllowedMentions.None);
        if (found > 0)
            return;
        await ShowError(failure ?? $"I could not find an item. Include the full item name or attach a screenshot of the whole tooltip.\n\n{ReportDetection}");
    }

    private async Task ShowResult(ScreenshotSearchResult result, bool original, string? imageLabel = null)
    {
        var embed = CreateEmbed(result);
        if (imageLabel != null)
            embed = embed.ToEmbedBuilder().WithFooter(imageLabel).Build();
        var buttons = CreateButtons(result);
        var otherFilters = OtherFilters(result);
        var details = otherFilters.Count == 0 ? null : "Other recognized filters · " + Format.Spoiler(string.Join(", ", otherFilters.Select(EscapeText)));
        using var file = details?.Length > DiscordConfig.MaxMessageSize
            ? new MemoryStream(Encoding.UTF8.GetBytes(string.Join('\n', otherFilters))) : null;
        const string filename = "other-recognized-filters.txt";
        if (!original)
        {
            if (file != null)
                await FollowupWithFileAsync(file, filename, embed: embed, components: buttons, allowedMentions: AllowedMentions.None, ephemeral: true);
            else
                await FollowupAsync(text: details, embed: embed, components: buttons, allowedMentions: AllowedMentions.None, ephemeral: true);
            return;
        }
        await ModifyOriginalResponseAsync(msg =>
        {
            msg.Embed = embed;
            msg.Components = buttons;
            msg.AllowedMentions = AllowedMentions.None;
            if (file != null)
                msg.Attachments = new[] { new FileAttachment(file, filename) };
            else if (details != null)
                msg.Content = details;
        });
    }

    private Task ShowError(string text) => ModifyOriginalResponseAsync(msg =>
        msg.Embed = new EmbedBuilder().WithDescription(text).WithColor(Color.Orange).Build());

    internal static async Task<DiscordAccountInfo?> WaitForPremium(Func<Task<DiscordAccountInfo?>> load,
        Func<DiscordAccountInfo, CancellationToken, Task> refresh, Func<Embed, Task> show, TimeSpan interval)
    {
        using var timer = new PeriodicTimer(interval);
        const int retries = 10;
        for (var remaining = retries; ; remaining--)
        {
            var account = await load();
            if (string.IsNullOrEmpty(account?.UserId))
            {
                await show(new EmbedBuilder().WithDescription("Run `/update-mc-user` to link your account, then try the search again.").Build());
                return null;
            }

            // A cached negative can be 15 minutes old. Only trust an unexpired paid tier.
            bool Active() => account.AccountTier >= AccountTier.PREMIUM && account.ExpiresAt > DateTime.UtcNow;
            var unavailable = false;
            if (!Active())
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    await refresh(account, timeout.Token);
                }
                catch (Exception e) when (e is Coflnet.Payments.Client.Client.ApiException or HttpRequestException or OperationCanceledException)
                {
                    unavailable = true;
                }
            }
            if (!unavailable && Active())
            {
                if (remaining < retries)
                    await show(new EmbedBuilder().WithDescription("Premium is active. Searching for your item…").WithColor(Color.Green).Build());
                return account;
            }

            var status = unavailable ? "I couldn’t check your Premium status."
                : $"Item search requires [Premium]({ScreenshotSearchService.Website}/premium).";
            var next = remaining == 0 ? "Automatic checks have ended. Run the search again once Premium is active."
                : $"I’ll check every minute and run your search as soon as Premium is active. Checks remaining · {remaining}";
            await show(new EmbedBuilder().WithDescription($"{status}\n\n{next}").WithColor(Color.Orange).Build());
            if (remaining == 0)
                return null;
            await timer.WaitForNextTickAsync();
        }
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

    internal static IEnumerable<string> FindImages(IMessage message)
        => message.Attachments.Concat((message as IUserMessage)?.ForwardedMessages?.SelectMany(f => f.Message.Attachments) ?? [])
            .Where(a => a.ContentType is "image/png" or "image/jpeg" or "image/webp" && GithubCommands.IsPublicIssueImage(a.Size, a.ContentType, a.Url))
            .Select(a => a.Url).Distinct(StringComparer.Ordinal);

    internal static string? FindDescription(IMessage message)
        => !string.IsNullOrWhiteSpace(message.Content) ? message.Content
            : (message as IUserMessage)?.ForwardedMessages?.Select(f => f.Message.Content).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));

    internal static Embed CreateEmbed(ScreenshotSearchResult result)
    {
        var source = result.FromMessage ? "message" : "screenshot";
        var title = string.IsNullOrEmpty(result.Title) ? "" : $"Read from the {source} · {EscapeText(Shorten(result.Title, 160))}\n\n";
        var filters = result.FiltersUnavailable && result.Filters.Count == 0 ? "Could not load filters. The search link shows all BIN listings for this item."
            : result.Filters.Count == 0 ? "No filters recognized."
            : result.Shown.Count == 0 ? "No recognized filters met your value settings."
            : string.Join('\n', result.Shown.Select(f => $"- {EscapeText(f.Text)}"));
        filters = Shorten(filters, 1900);
        if (result.FiltersUnavailable && result.Filters.Count > 0)
            filters += "\nOther filters could not be loaded.";
        if (result.HiddenCount > 0)
            filters += $"\n-# {result.HiddenCount} more recognized filters are included in the full search.";
        var lowball = result.Lowball != null ? Describe(result.Lowball) + "\n\n"
            : result.ColorUnreadable ? "I couldn’t verify the color. Prices are hidden because the color can change the value. Try an original tooltip showing the full hex code.\n\n"
            : !result.FromMessage && result.Filters.ContainsKey("Color") ? "No reliable lowball price for this exact color.\n\n"
            : result.Filters.GetValueOrDefault("Stars") == StarReader.UnknownMasterStars
                ? "No lowball price, the master star number could not be read. Try a screenshot with GUI scale 2 or higher.\n\n" : "";
        var countPrefix = result.CountIsLowerBound ? "at least " : "";
        var auctions = result.TotalCount switch
        {
            null when result.FiltersUnavailable || result.ColorUnreadable => "",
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
            .WithColor(result.ColorUnreadable ? Color.Orange : Color.Green)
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
