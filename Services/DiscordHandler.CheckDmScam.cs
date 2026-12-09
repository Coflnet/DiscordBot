using System.Text;
using System.Text.RegularExpressions;
using Coflnet.Discord;
using Discord;
using Discord.WebSocket;

/// <summary>
/// "check DM" scam: the scammer pings someone with "check dm for guide" and sends the phishing link by DM,
/// so the server message has no link. The same goes for a ping with a Discord app authorization link
/// ("discord.com/oauth2/authorize?client_id=..."), which gets the victim to authorize a malicious app.
/// Only accounts without any other message in the guild are banned.
/// </summary>
public partial class DiscordHandler
{
    /// <summary>Outcome of looking at the author's other guild messages.</summary>
    public enum AuthorHistory { None, HasOther, Unknown }

    // Target of the scam: a DM or inbox ("dm", "d.m", "dms", "pm", "inbox", "direct messages").
    private const string DmTarget = @"(?:d[\s.]?m|pm|direct\s+messages?|private\s+messages?|inbox)s?\b";
    private const string DmWord = @"d[\s.]?m";
    private const string YourPronoun = @"(?:your|ur|yr)";
    // "i have to check dms" / "i'll check dms later" talk about the speaker's own DMs, the scammer directs the victim.
    private const string FirstPerson =
        @"\b(?:i|i'll|ill|i\s+will|i\s+have\s+to|i\s+need\s+to|i\s+gotta|i\s+must|i\s+should|let\s+me|lemme|gonna|wanna)\s+(?:(?:just|also|now)\s+)?";

    // "check DM" phrasings, matched case-insensitively on normalized text. Extend here.
    private static readonly string[] CheckDmPatterns =
    [
        $@"(?<!{FirstPerson})\bche?c?k[\s:\-]*(?:{YourPronoun}[\s:\-]*)?{DmTarget}",
        $@"\b(?:open|see|read|look\s+at)\s+{YourPronoun}\s+{DmTarget}",
        $@"\b(?:sent|send|sending)\s+(?:you|u)\s+(?:an?\s+)?(?:{DmWord}|direct\s+message|pm)s?\b",
        $@"\bi\s+(?:just\s+)?(?:{DmWord}|pm)(?:'?e?d)\s+(?:you|u)\b",
        $@"\b{DmWord}(?:'?ing|ming)\s+(?:you|u)\b",
    ];

    private static readonly Regex CheckDmRegex = new(
        string.Join('|', CheckDmPatterns.Select(p => $"(?:{p})")),
        RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100)); // own literal: static init order across partial files

    // Discord OAuth2 app authorization link, with or without scheme, also via the api path or ptb/canary.
    private static readonly Regex DiscordAuthLinkRegex = new(
        @"(?<![\w.-])(?:(?:www|ptb|canary)\.)?discord(?:app)?\.com/+(?:api/+(?:v\d+/+)?)?oauth2/+authorize",
        RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    private static readonly Regex MarkdownCharRegex = new(@"[*_~|`]", RegexOptions.Compiled);

    private static readonly MessageType[] RealMessageTypes = [MessageType.Default, MessageType.Reply];

    private readonly InviteScamGuard checkDmScamGuard = new();

    internal static bool HasCheckDmText(string? content)
        => MatchesNormalized(CheckDmRegex, content);

    /// <summary>A Discord app authorization link ("discord.com/oauth2/authorize?client_id=..."), also split by markdown or look-alike dots.</summary>
    internal static bool HasDiscordAuthLink(string? content)
        => MatchesNormalized(DiscordAuthLinkRegex, content is null ? null : NormalizeLookAlikeDots(content).Replace('\\', '/'));

    private static bool MatchesNormalized(Regex regex, string? content)
    {
        if (string.IsNullOrEmpty(content))
            return false;
        var visible = InvisibleCharRegex.Replace(content, "").Normalize(NormalizationForm.FormKC).Replace('’', '\'');
        try
        {
            return regex.IsMatch(MarkdownCharRegex.Replace(visible, ""));
        }
        catch (RegexMatchTimeoutException)
        {
            return false; // a timeout must never abort the moderation of the message
        }
    }

    /// <summary>True when any mentioned user (including a reply ping) is not the author.</summary>
    internal static bool PingsOtherUser(ulong authorId, IEnumerable<ulong> mentionedUserIds)
        => mentionedUserIds.Any(id => id != authorId);

    /// <summary>
    /// Classifies the author's guild search result. Only Default/Reply messages other than the current one
    /// count; system messages (join, pins, ...) do not. Anything uncertain is Unknown or HasOther, never None.
    /// </summary>
    internal static AuthorHistory ClassifyAuthorHistory(
        IReadOnlyCollection<(ulong Id, MessageType Type, ulong AuthorId)> messages, int totalResults, ulong currentMessageId,
        ulong authorId, bool indexNotYetAvailable = false, bool deepIndexRunning = false)
    {
        if (indexNotYetAvailable || deepIndexRunning)
            return AuthorHistory.Unknown;
        // the search may return context messages of other users
        var own = messages.Where(m => m.AuthorId == authorId).ToList();
        if (own.Any(m => m.Id != currentMessageId && RealMessageTypes.Contains(m.Type)))
            return AuthorHistory.HasOther;
        // results we did not receive could be real messages
        return totalResults > own.Count ? AuthorHistory.HasOther : AuthorHistory.None;
    }

    /// <summary>A ping of another user with "check DM" text or a Discord app authorization link.</summary>
    internal static bool IsCheckDmPost(string? content, ulong authorId, IEnumerable<ulong> mentionedUserIds)
        => (HasCheckDmText(content) || HasDiscordAuthLink(content)) && PingsOtherUser(authorId, mentionedUserIds);

    /// <summary>True when every pinged user other than the author is protected: scammers ping victims, not staff.</summary>
    internal static bool AllOtherPingedProtected(ulong authorId, IEnumerable<ulong> mentionedUserIds, Func<ulong, bool> isProtected)
    {
        var others = mentionedUserIds.Where(id => id != authorId).ToList();
        return others.Count > 0 && others.All(isProtected);
    }

    // Pinged users that are not cached as guild member count as not protected.
    private static bool IsPingedUserProtected(SocketGuild guild, ulong userId)
        => guild.GetUser(userId) is { } u
        && IsProtectedMember(guild.OwnerId, u.Id, u.Roles.Select(r => r.Id), u.GuildPermissions);

    /// <summary>A check-DM message that pings at least one non-protected user.</summary>
    private static bool IsCheckDmScamMessage(SocketGuild guild, string? content, ulong authorId, IEnumerable<ulong> mentionedUserIds)
    {
        var mentioned = mentionedUserIds.ToList();
        return IsCheckDmPost(content, authorId, mentioned)
            && !AllOtherPingedProtected(authorId, mentioned, id => IsPingedUserProtected(guild, id));
    }

    internal static bool ShouldBanCheckDm(string? content, ulong authorId, IEnumerable<ulong> mentionedUserIds, AuthorHistory history)
        => IsCheckDmPost(content, authorId, mentionedUserIds) && history == AuthorHistory.None;

    private const string CheckDmSelfDeleteBanReason = "Auto-ban: pinged a user with 'check DM' or an app authorization link and deleted the message (DM scam)";

    /// <returns>true if the message was handled (banned or deleted) and processing should stop.</returns>
    private async Task<bool> HandleCheckDmScam(IncomingMessage msg)
    {
        if (msg.Guild is not SocketGuild guild
            || !IsInviteScamGuild(guild.Id)
            || !IsCheckDmScamMessage(guild, msg.Content, msg.Author.Id, msg.MentionedUsers.Select(u => u.Id)))
            return false;

        var userId = msg.Author.Id;
        if (!checkDmScamGuard.TryEnter(guild.Id, userId, DateTimeOffset.UtcNow))
            return false;

        var member = await TryGetFreshMember(guild.Id, userId);
        if (member == null || IsProtectedMember(guild.OwnerId, member.Id, member.RoleIds, member.GuildPermissions))
        {
            checkDmScamGuard.Clear(guild.Id, userId);
            return false;
        }

        var history = await GetAuthorHistory(guild, userId, msg.Id);
        if (history == AuthorHistory.Unknown)
            checkDmScamGuard.Clear(guild.Id, userId);
        if (history != AuthorHistory.None)
            return false;

        ForgetBotDelete(msg.Id); // banned: the self-delete tracking must not ban a second time
        await BanCheckDmScammer(msg, member);
        return true;
    }

    private async Task<AuthorHistory> GetAuthorHistory(SocketGuild guild, ulong userId, ulong currentMessageId)
    {
        try
        {
            var search = new SearchGuildMessages
            {
                AuthorIds = new[] { userId },
                Limit = DiscordConfig.MaxGuildMessageSearchLimit,
                IncludeNsfw = true,
            };
            var data = await guild.SearchMessagesAsync(search);
            var messages = data.Messages.Select(m => (m.Id, m.Type, m.Author.Id)).ToList();
            var history = ClassifyAuthorHistory(messages, data.TotalResults, currentMessageId, userId,
                data.IndexNotYetAvailable, data.DoingDeepHistoricalIndex);
            if (history == AuthorHistory.Unknown)
                logger.LogWarning("Message search index of guild {guildId} not ready (retry after {retry}s), not judging check-DM message of user {userId}",
                    guild.Id, data.RetryAfter, userId);
            return history;
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Could not search the messages of user {userId} in guild {guildId}, not acting on the check-DM message", userId, guild.Id);
            return AuthorHistory.Unknown;
        }
    }

    private async Task BanCheckDmScammer(IncomingMessage msg, IGuildUser user)
    {
        try
        {
            await TryNotifyBeforeBan(user);
            await user.BanAsync(1, "Auto-ban: pinged a user with 'check DM' or an app authorization link and has no other messages (DM scam)");
            logger.LogInformation("Banned user {userId} in guild {guildId} for the check-DM scam", user.Id, user.GuildId);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failed to ban check-DM scam user {userId} in guild {guildId}", user.Id, user.GuildId);
            checkDmScamGuard.Clear(user.GuildId, user.Id);
            await TryDeleteMessage(msg.Channel.Id, msg.Id);
        }
    }
}
