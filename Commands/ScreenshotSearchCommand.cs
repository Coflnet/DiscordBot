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
            await FollowupAsync("There is no png or jpg image attached to this message.", ephemeral: true);
            return;
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        if (await images.DownloadIssueImage(url, timeout.Token) is not { } image)
        {
            await FollowupAsync("The image could not be loaded.", ephemeral: true);
            return;
        }
        if (await search.Search(image.Data, timeout.Token) is not { } result)
        {
            await FollowupAsync("Could not find an item on this image. It needs to be an original screenshot (no photo, not resized) "
                + "with the whole description of the item. Cropping it to the description can help.", ephemeral: true);
            return;
        }
        await FollowupAsync(embed: CreateEmbed(result), components: CreateButtons(result), ephemeral: true);
    }

    internal static string? FindImage(IMessage message)
        => message.Attachments.Concat((message as IUserMessage)?.ForwardedMessages?.SelectMany(f => f.Message.Attachments) ?? [])
            .FirstOrDefault(a => a.ContentType is "image/png" or "image/jpeg" && GithubCommands.IsPublicIssueImage(a.Size, a.ContentType, a.Url))?.Url;

    internal static Embed CreateEmbed(ScreenshotSearchResult result)
    {
        var filters = result.Filters.Count == 0 ? "No filters found, searching for all of them."
            : string.Join('\n', result.Shown.Select(f => $"- {f.Text}"));
        if (result.HiddenCount > 0)
            filters += $"\n-# and {result.HiddenCount} less valuable, the search includes them too";
        var auctions = result.TotalCount switch
        {
            null => "The auctions could not be loaded, the link still works.",
            0 => "No active auction matches all filters, remove some of them on the website.",
            var count => $"**{count}** active, the cheapest:\n" + string.Join('\n', result.Cheapest.Select(a =>
                $"[{a.Price.ToString("N0", CultureInfo.InvariantCulture)} coins]({ScreenshotSearchService.Website}/auction/{a.Uuid}) {Format.Sanitize(a.ItemName)}"))
        };
        return new EmbedBuilder()
            .WithTitle(result.Item.Name)
            .WithUrl(ScreenshotSearchService.SearchUrl(result.Item.Tag, result.Filters))
            .WithDescription($"{filters}\n\n{auctions}")
            .WithFooter("Read from the screenshot, check the filters before you buy")
            .WithColor(Color.Green)
            .Build();
    }

    internal static MessageComponent CreateButtons(ScreenshotSearchResult result)
    {
        var buttons = new ComponentBuilder();
        var url = ScreenshotSearchService.SearchUrl(result.Item.Tag, result.Filters);
        // the title of the embed has the same link
        if (url.Length <= MaxButtonUrlLength)
            buttons.WithButton("Open search", style: ButtonStyle.Link, url: url);
        if (result.Filters.Count > 0)
            buttons.WithButton("Without filters", style: ButtonStyle.Link, url: ScreenshotSearchService.SearchUrl(result.Item.Tag, []));
        return buttons.Build();
    }
}
