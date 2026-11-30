using Discord;

namespace Coflnet.DiscordBot.Moderation;

/// <summary>The facts about a gateway message that decide whether it is kept for moderation.</summary>
public readonly record struct RetentionCandidate(
    ulong? GuildId,
    ulong AuthorId,
    ulong SelfId,
    MessageType Type,
    bool IsEphemeral,
    bool IsWebhook,
    ulong? InteractionUserId,
    bool IsPublicChannel);

public static class MessageRetention
{
    /// <summary>The decision facts of a gateway message, kept apart from the Discord.Net types so the decision stays testable.</summary>
    public static RetentionCandidate CandidateOf(IMessage message, ulong? guildId, ulong selfId, ulong? interactionUserId, bool isPublicChannel) => new(
        guildId, message.Author?.Id ?? 0, selfId, message.Type, message.Flags?.HasFlag(MessageFlags.Ephemeral) ?? false,
        message.Author?.IsWebhook ?? false, interactionUserId, isPublicChannel);

    public static bool ShouldRetain(RetentionCandidate message)
    {
        if (message.GuildId != IssueEvidenceService.CoflnetGuildId)
            return false;
        if (!message.IsPublicChannel || message.AuthorId == 0)
            return false;
        if (!IsUserMessage(message.Type) || message.IsEphemeral || message.AuthorId == message.SelfId)
            return false;
        // plain webhooks are the in-game chat forwarder, interaction webhooks are user-installed apps
        return !message.IsWebhook || message.InteractionUserId != null;
    }

    /// <summary>
    /// @everyone can read a channel when it can view it and, for voice and stage chat, also connect.
    /// The channel overwrite wins over the role permission; unset keeps the role value.
    /// </summary>
    public static bool EveryoneCanRead(bool isVoice, bool roleView, PermValue? viewOverwrite, bool roleConnect, PermValue? connectOverwrite) =>
        Resolve(roleView, viewOverwrite) && (!isVoice || Resolve(roleConnect, connectOverwrite));

    private static bool Resolve(bool rolePermission, PermValue? overwrite) => overwrite switch
    {
        PermValue.Allow => true,
        PermValue.Deny => false,
        _ => rolePermission,
    };

    /// <summary>
    /// Whether an update carries a new state of the message: an edit, or a finished app response.
    /// Link previews and pins carry neither, loading placeholders are not final.
    /// </summary>
    public static bool AcceptsUpdate(DateTimeOffset? editedAt, bool isInteractionResponse, MessageFlags? flags)
    {
        if (flags?.HasFlag(MessageFlags.Loading) == true)
            return false;
        return editedAt != null || isInteractionResponse;
    }

    /// <summary>A partial update (uncached message) lacks content and creation time and would be stored as an empty version.</summary>
    public static bool IsCompleteUpdate(string? content, DateTimeOffset timestamp) =>
        content != null && timestamp.Ticks != 0;

    private static bool IsUserMessage(MessageType type) =>
        type is MessageType.Default or MessageType.Reply or MessageType.ApplicationCommand or MessageType.ContextMenuCommand;

    /// <summary>Every section is read on its own so one odd part cannot lose the rest; errors go to <paramref name="onSectionError"/> with the section name only.</summary>
    public static RetainedMessage ToRetained(ulong guildId, ulong channelId, IMessage message, ulong? interactionUserId,
        long version = RetainedMessage.OriginalVersion, Action<string, Exception>? onSectionError = null)
    {
        var user = message as IUserMessage;
        T Section<T>(string name, Func<T> read, T fallback)
        {
            try
            {
                return read();
            }
            catch (Exception error)
            {
                onSectionError?.Invoke(name, error);
                return fallback;
            }
        }
        var reference = Section("reference", () => ForwardReference(message.Reference), null);
        return new()
        {
            ChannelId = channelId,
            MessageId = message.Id,
            Version = version,
            GuildId = guildId,
            AuthorId = Section("author", () => message.Author?.Id ?? 0, 0UL),
            AuthorUsername = Section("author", () => message.Author?.Username ?? string.Empty, string.Empty),
            Content = Section("content", () => message.Content ?? string.Empty, string.Empty),
            Embeds = Section("embeds", () => ToEmbeds(message.Embeds), []),
            Attachments = Section("attachments", () => ToAttachments(message.Attachments), []),
            Forwarded = Section("forwards", () => ToForwarded(user?.ForwardedMessages, reference != null), []),
            ForwardOriginChannelId = reference == null ? null : OrNull(reference.ChannelId),
            ForwardOriginMessageId = reference == null ? null : OrNull(reference.MessageId),
            Extras = MessageTextExtractor.ExtraLines(message, onSectionError),
            CreatedAt = message.Timestamp,
            EditedAt = Section("edit time", () => user?.EditedTimestamp, null),
            IsPlaceholder = Section("flags", () => message.Flags?.HasFlag(MessageFlags.Loading) == true, false),
            InteractionUserId = interactionUserId ?? 0,
        };
    }

    private static ulong? OrNull(Optional<ulong> value) => value.IsSpecified ? value.Value : null;

    private static MessageReference? ForwardReference(MessageReference? reference) =>
        reference is { ReferenceType: { IsSpecified: true, Value: MessageReferenceType.Forward } } ? reference : null;

    /// <summary>Snapshot text, embeds and attachments; the placeholder only when a forward arrived without snapshots.</summary>
    public static List<RetainedForward> ToForwarded(IEnumerable<MessageSnapshot>? snapshots, bool isForward)
    {
        var forwards = (snapshots ?? []).Where(s => s.Message != null).Select(s => ToForward(s.Message)).ToList();
        if (forwards.Count == 0 && isForward)
            forwards.Add(new RetainedForward("(forwarded message without a delivered snapshot)", [], [], [], null, null));
        return forwards;
    }

    private static RetainedForward ToForward(IMessage snapshot) =>
        new(snapshot.Content ?? string.Empty, ToEmbeds(snapshot.Embeds), ToAttachments(snapshot.Attachments),
            MessageTextExtractor.ExtraLines(snapshot), snapshot.Author?.Id, snapshot.Author?.Username);

    public static List<RetainedEmbed> ToEmbeds(IEnumerable<IEmbed>? embeds) =>
        embeds?.Select(e => new RetainedEmbed(e.Title, e.Description, e.Url, e.Author?.Name, e.Author?.Url, e.Footer?.Text,
            e.Image?.Url, e.Thumbnail?.Url, (e.Fields.IsDefault ? [] : e.Fields).Select(f => new RetainedField(f.Name, f.Value)).ToList())).ToList() ?? [];

    public static List<RetainedAttachment> ToAttachments(IEnumerable<IAttachment>? attachments) =>
        attachments?.Select(a => new RetainedAttachment(a.Filename, a.Url)).ToList() ?? [];
}
