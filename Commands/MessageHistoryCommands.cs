using Discord;
using Discord.Interactions;

namespace Coflnet.DiscordBot.Moderation;

public class MessageHistoryCommands(IRetainedMessageStore store, ILogger<MessageHistoryCommands> logger) : InteractionModuleBase
{
    public const string CommandName = "message-history";
    public const string BeforeOptionName = "before";
    public const string AfterVersionOptionName = "after-version";

    [SlashCommand(CommandName, "Show who wrote the messages before a message, including deleted ones")]
    [DefaultMemberPermissions(GuildPermission.ManageMessages)]
    [RequireContext(ContextType.Guild)]
    [RequireUserPermission(ChannelPermission.ManageMessages)]
    public async Task MessageHistory(
        [Summary(BeforeOptionName, "Message link or id, default is now")] string? before = null,
        [Summary("count", "How many messages to show, 1 pages through the versions of one message")][MinValue(1)][MaxValue(10)] int count = 5,
        [Summary(AfterVersionOptionName, "Continue after this version, only with before and count 1")][MinValue(0)] long? afterVersion = null)
    {
        if (Context.Interaction.GuildId != IssueEvidenceService.CoflnetGuildId)
        {
            await RespondAsync("This command only works in the Coflnet server.", ephemeral: true);
            return;
        }
        if (!await EnsureChannelPermissionAsync())
            return;
        var request = ParseRequest(before, count, afterVersion, Context.Interaction.GuildId, Context.Channel.Id);
        if (request.Error != null)
        {
            await RespondAsync(request.Error, ephemeral: true);
            return;
        }
        if (!store.IsEnabled)
        {
            await RespondAsync(MessageHistoryFormatter.NotConfigured, ephemeral: true);
            return;
        }
        await DeferAsync(ephemeral: true);
        await ReplyWithHistory(request);
    }

    // RequireUserPermission throws for a null channel (access is denied) but treats a channel that is not a guild
    // channel as having all permissions, so the check is repeated here and denies whenever channel or user is unknown.
    private async Task<bool> EnsureChannelPermissionAsync()
    {
        if (HasManageMessages(Context.User as IGuildUser, Context.Channel as IGuildChannel))
            return true;
        await RespondAsync("The channel could not be determined or you lack Manage Messages here, so the history is not shown.", ephemeral: true);
        return false;
    }

    internal static bool HasManageMessages(IGuildUser? user, IGuildChannel? channel) =>
        user != null && channel != null && user.GetPermissions(channel).ManageMessages;

    private async Task ReplyWithHistory(HistoryRequest request)
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            var upperBound = request.Before ?? SnowflakeUtils.ToSnowflake(now.AddMinutes(1));
            var history = await store.GetBeforeAsync(Context.Channel.Id, upperBound, request.Count, now, request.AfterVersion);
            await SendReply(MessageHistoryFormatter.Format(history));
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not read message history of channel {channelId}", Context.Channel.Id);
            await FollowupAsync("Could not read the message history. Check the bot logs.", ephemeral: true);
        }
    }

    // The file goes with the first followup so a later failure cannot lose it.
    private async Task SendReply(MessageHistoryReply reply)
    {
        for (var i = 0; i < reply.Chunks.Count; i++)
        {
            if (i == 0 && reply.File != null)
                await SendFirstWithFile(reply.Chunks[0], reply.File);
            else
                await FollowupAsync(reply.Chunks[i], ephemeral: true, allowedMentions: AllowedMentions.None);
        }
    }

    private async Task SendFirstWithFile(string text, byte[] bytes)
    {
        using var file = new MemoryStream(bytes);
        await FollowupWithFileAsync(file, MessageHistoryFormatter.FileName, text, ephemeral: true, allowedMentions: AllowedMentions.None);
    }

    internal record HistoryRequest(ulong? Before, int Count, long? AfterVersion, string? Error);

    /// <summary>after-version continues one message, so it needs before (that message id + 1) and a count of 1.</summary>
    internal static HistoryRequest ParseRequest(string? before, int count, long? afterVersion, ulong? guildId, ulong channelId)
    {
        var parsed = ParseBefore(before, guildId, channelId);
        if (parsed.Error != null)
            return new(null, count, afterVersion, parsed.Error);
        if (count is < 1 or > 10)
            return new(null, count, afterVersion, "The count must be between 1 and 10.");
        if (afterVersion == null)
            return new(parsed.MessageId, count, null, null);
        if (afterVersion < 0 || parsed.MessageId is null or 0 || count != 1)
            return new(null, count, afterVersion, "The option after-version only works together with before (the message id + 1 shown in the previous page) and a count of 1.");
        return new(parsed.MessageId, count, afterVersion, null);
    }

    internal readonly record struct BeforeInput(ulong? MessageId, string? Error);

    /// <summary>Accepts nothing (now), a bare message id or a link to a message of this very channel.</summary>
    internal static BeforeInput ParseBefore(string? input, ulong? guildId, ulong channelId)
    {
        if (string.IsNullOrWhiteSpace(input))
            return new(null, null);
        input = input.Trim();
        if (ulong.TryParse(input, out var id))
            return new(id, null);
        var linked = GithubCommands.ExactMessageId(input, guildId, channelId);
        if (linked != null)
            return new(linked, null);
        var match = GithubCommands.DiscordMessageLink.Match(input);
        if (match.Success && match.Groups["guild"].Value == guildId?.ToString())
            return new(null, "Run this command in the channel the message is in.");
        return new(null, "Give a message link from this server or a message id.");
    }
}
