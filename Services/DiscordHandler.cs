using Coflnet.DiscordBot.Moderation;


// Add services to the container.
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Cassandra.Data.Linq;
using Coflnet.Core;
using Coflnet.Discord;
using Coflnet.Sky.Chat.Client.Model;
using Discord;
using Discord.Interactions;
using Discord.Net;
using Discord.Audio;
using Discord.WebSocket;
using Newtonsoft.Json;
using Coflnet.DiscordBot.Phone;
using Coflnet.DiscordBot.Telemetry;
using System.Diagnostics;

public class DiscordHandler : BackgroundService
{
    private const int RealtimeVoiceBufferMilliseconds = 100;
    private const int PhoneAcknowledgementPcmBytes = 48000 * 2 * sizeof(short) * 2;
    private static readonly TimeSpan PhoneAcknowledgementTimeout = TimeSpan.FromSeconds(15);
    private readonly ILogger<DiscordHandler> logger;
    private readonly IConfiguration _config;
    private DiscordSocketClient? client;
    private InteractionService? interactionService;
    private readonly SemaphoreSlim interactionInitializationLock = new(1, 1);
    private bool interactionServiceInitialized;
    private int phoneStateRecovered;
    private IServiceProvider _serviceProvider;
    private ChatService chatService;
    private HashSet<string> ChatWebhooks = new();
    private Persistence persistence;
    private readonly IRetainedMessageStore retainedMessages;
    private UserInfoUpdater userInfoUpdater;
    private FaqService faqService;
    private Dictionary<string, string[]> QuickResponses = new(){
        {"!new-user", ["## (Quick tutorial for MORE flips)",
        "1. Use /cofl setgui cofl (Makes it so you don't have to move your mouse while buying)",
        "2. When there is a BED (A countdown auction) Don't spam your mouse like crazy, but rather keep it at either 8-10~ cps. (Because of a hypixel mechanic it will just not register any other clicks and it will seem like you are just not clicking in the gui)",
        "3. Set a Keybind to open next/best flip in your Minecraft settings (under the skycofl section). When holding the keybind it automatically opens the flip without having to click on the flip message (not bannable)",
        "## (Premium+ advice)",
        "4. Use the /cofl switchregion us instance for lower ping (if your playing minecraft from America)  "
        ]},
        {"!wm", new[]{
            "Using the mod over the website to flip is better and faster, because you can get the flips in-game, without having to copy the link from the website, saving you a lot of time"
        } }
    };

    // Nitro scam link regex (ported from Node.js bot)
    private static readonly Regex NitroRegex = new(
        @"((.*http.*)(.*nitro.*))|((.*nitro.*)(.*http.*))|((.*http.*)(.* gift.*))|((.* gift.*)(.*http.*))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static bool IsNitroScamLink(string content) => NitroRegex.IsMatch(content);

    // Scam replies like "ASK here Please 0P£N-A-TlCk£T > http://discordapp.com/invite/complaint"
    // or "consult the team directly☞ https://discord.gg/complaint"
    private static readonly Regex InviteScamRegex = new(
        @"(?:\.com/invite|(?<![\w.-])discord\.gg)/complaint(?![\w-])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    // Known URL shorteners: a "complaint" path there is a scam link, on forums or reddit it is a normal thread.
    private static readonly string[] UrlShortenerHosts =
        ["rebrand.ly", "bit.ly", "tinyurl.com", "cutt.ly", "t.ly", "is.gd", "shorturl.at", "tiny.cc", "rb.gy"];

    private static readonly Regex ShortenerComplaintRegex = new(
        @"(?<![\w.-])(?:www\.)?(?:" + string.Join('|', UrlShortenerHosts.Select(Regex.Escape))
            + @")/(?:[^\s/]*/)*[^\s/]*complaint",
        RegexOptions.IgnoreCase | RegexOptions.Compiled, RegexTimeout);

    // Look-alike dots (U+FF61, U+FF0E, U+3002) used to evade link filters.
    private static readonly char[] LookAlikeDots = ['\uFF61', '\uFF0E', '\u3002'];

    // A look-alike dot in a URL: inside an http(s):// or www token, or with the TLD directly followed by "/".
    // Plain chat like "hi。im new" or "sold for 5m。nice" must not match.
    private static readonly Regex ObfuscatedLinkRegex = new(
        @"(?:https?://|www)\S*[A-Za-z0-9-][\uFF61\uFF0E\u3002][A-Za-z]{2,10}(?![A-Za-z])"
            + @"|[A-Za-z0-9-][\uFF61\uFF0E\u3002][A-Za-z]{2,10}/",
        RegexOptions.IgnoreCase | RegexOptions.Compiled, RegexTimeout);

    // A discord invite with optional scheme; "host" ends where the invite path starts.
    // No lookbehind: joining split lines can glue a word onto the domain.
    private static readonly Regex DiscordInviteRegex = new(
        @"(?<host>(?:https?://)?discord(?:app)?\.com)/invite/[\w-]+|(?<host>(?:https?://)?discord\.gg)/[\w-]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled, RegexTimeout);

    // Quote, list, header and markdown characters scammers put around each fragment of a split link.
    private static readonly char[] LineEdgeNoise = [' ', '\t', '\r', '>', '*', '_', '~', '|', '`', '<', '#', '-'];

    private static readonly Regex InvisibleCharRegex = new(@"[\u00AD\u200B-\u200D\u2060\uFEFF]", RegexOptions.Compiled);

    // Strong scam text and weak phrases, matched case-insensitively. Extend here.
    private static readonly string[] StrongScamTexts = ["0P£N"];
    private static readonly string[] WeakScamPhrases =
        ["walk you through this", "consult the team directly", "talk to the tech team"];

    // Headlines of fake support posts. Scammers rotate the link, so these ban with any invite or app link.
    private static readonly string[] FakeSupportHeadlines =
        ["use the appropriate forum for your inquiry", "share your questions / issues below"];

    // Known scam servers and apps. Extend here.
    private static readonly string[] BlacklistedInviteCodes = ["9uqFCxHBe"];
    private static readonly string[] BlacklistedAppIds = ["1515168788717375579"];

    private static readonly Regex BlacklistedLinkRegex = new(
        @"(?:discord(?:app)?\.com/invite|(?<![\w.-])discord\.gg)/(?:" + string.Join('|', BlacklistedInviteCodes) + @")(?![\w-])"
            + @"|discord(?:app)?\.com/(?:api/)?oauth2/authorize\?(?:[^\s>#]*&)?client_id=(?:" + string.Join('|', BlacklistedAppIds) + @")(?!\d)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled, RegexTimeout);

    private static readonly Regex InviteOrAppLinkRegex = new(
        @"discord(?:app)?\.com/(?:invite/[\w-]|(?:api/)?oauth2/authorize\?)|(?<![\w.-])discord\.gg/[\w-]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled, RegexTimeout);

    private static readonly TimeSpan InviteScamMaxMemberAge = TimeSpan.FromDays(2);

    internal static string NormalizeLookAlikeDots(string content)
        => string.Join('.', content.Split(LookAlikeDots));

    internal static bool HasInviteScamLink(string? content)
    {
        if (string.IsNullOrEmpty(content))
            return false;
        var normalized = NormalizeLookAlikeDots(content);
        return InviteScamRegex.IsMatch(normalized) || ShortenerComplaintRegex.IsMatch(normalized)
            || HasBlacklistedLink(content) || HasSplitInviteLink(content);
    }

    private static string NormalizeLink(string content)
        => NormalizeLookAlikeDots(InvisibleCharRegex.Replace(content, ""));

    internal static bool HasBlacklistedLink(string? content)
        => !string.IsNullOrEmpty(content) && BlacklistedLinkRegex.IsMatch(NormalizeLink(content));

    // Invisible characters, fullwidth letters and extra spaces must not hide a headline.
    private static bool HasFakeSupportHeadline(string? content)
        => !string.IsNullOrEmpty(content)
        && ContainsAny(Regex.Replace(InvisibleCharRegex.Replace(content, "").Normalize(NormalizationForm.FormKC), @"\s+", " "),
            FakeSupportHeadlines);

    private static bool IsFakeSupportPost(string? content)
        => HasFakeSupportHeadline(content) && InviteOrAppLinkRegex.IsMatch(NormalizeLink(content!));

    internal static bool HasObfuscatedLink(string? content)
        => !string.IsNullOrEmpty(content)
        && (ObfuscatedLinkRegex.IsMatch(content) || HasSplitInviteLink(content));

    /// <summary>
    /// Joins a link split over quoted lines, e.g. "> ht\n> tp://di\n> scordapp。\n> com\invite\x"
    /// becomes "http://discordapp.com/invite/x".
    /// </summary>
    internal static string CollapseSplitLink(string content) => string.Concat(CleanLines(content));

    private static string[] CleanLines(string content) => content.Split('\n').Select(CleanLine).ToArray();

    // Fullwidth letters, slashes and dots fold to ASCII (NFKC); only the line edges are trimmed,
    // so markdown inside a line ("discord.gg/**coflnet**") stays and cannot complete an invite.
    private static string CleanLine(string line)
    {
        var visible = InvisibleCharRegex.Replace(line, "").Normalize(NormalizationForm.FormKC);
        return NormalizeLookAlikeDots(visible).Replace('\\', '/').Trim(LineEdgeNoise);
    }

    /// <summary>
    /// A discord invite whose scheme or domain is split over several lines. Nobody splits a legitimate
    /// invite that way, so it counts as scam link and obfuscated link and bans on its own.
    /// A line break after "discord.gg/" is not enough: people end lines there when asking about a link.
    /// </summary>
    internal static bool HasSplitInviteLink(string? content)
    {
        if (string.IsNullOrEmpty(content) || !content.Contains('\n'))
            return false;
        var lines = CleanLines(content);
        var lineEnds = LineEnds(lines);
        return DiscordInviteRegex.Matches(string.Concat(lines)).Any(m => SplitsHost(m, lineEnds));
    }

    private static List<int> LineEnds(string[] lines)
    {
        var ends = new List<int>(lines.Length);
        var offset = 0;
        foreach (var line in lines)
        {
            offset += line.Length;
            ends.Add(offset);
        }
        return ends;
    }

    private static bool SplitsHost(Match match, List<int> lineEnds)
    {
        var host = match.Groups["host"];
        var hostEnd = host.Index + host.Length;
        return lineEnds.Any(end => end > match.Index && end <= hostEnd);
    }

    private static bool ContainsAny(string? content, string[] phrases)
        => !string.IsNullOrEmpty(content)
        && phrases.Any(p => content.Contains(p, StringComparison.OrdinalIgnoreCase));

    internal static bool HasStrongScamText(string? content) => ContainsAny(content, StrongScamTexts);

    internal static bool HasInviteScamText(string? content)
        => HasStrongScamText(content) || ContainsAny(content, WeakScamPhrases)
        || HasFakeSupportHeadline(content);

    internal static bool IsInviteScamCandidate(string? content)
        => HasInviteScamLink(content) || HasInviteScamText(content) || HasObfuscatedLink(content);

    /// <summary>
    /// Bans when at least two signals match: recent join, scam text, scam link, obfuscated link.
    /// A recent join only counts next to a strong signal (0P£N text, scam link, obfuscated link),
    /// the weak "walk you through this" phrase counts on its own.
    /// A discord invite split over lines is both a scam link and an obfuscated link, so it bans on its own.
    /// So does a fake support headline next to any invite or app link.
    /// </summary>
    internal static bool ShouldBanInviteScam(string? content, DateTimeOffset? joinedAt, DateTimeOffset now)
    {
        if (IsFakeSupportPost(content))
            return true;
        var recentJoin = joinedAt != null && now - joinedAt.Value < InviteScamMaxMemberAge;
        bool[] strong = [HasStrongScamText(content), HasInviteScamLink(content), HasObfuscatedLink(content)];
        var strongCount = strong.Count(s => s);
        var weak = !HasStrongScamText(content) && HasInviteScamText(content);
        var joinSignal = recentJoin && strongCount > 0;
        return strongCount + (weak ? 1 : 0) + (joinSignal ? 1 : 0) >= 2;
    }

    // "<@victim> check dm for guide". Deliberately not "check the dm settings".
    private static readonly Regex CheckDmRegex = new(
        @"\bcheck\s+(?:(?:ur|your|my)\s+)?dm(?:'?s)?\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled, RegexTimeout);

    /// <summary>
    /// Pings someone else (mention or reply) and tells them to check their DMs. Regular members write
    /// this too, so it only counts together with having no other messages.
    /// </summary>
    internal static bool IsDmLure(string? content, ulong authorId, IEnumerable<ulong> mentionedUserIds)
        => !string.IsNullOrEmpty(content)
        && mentionedUserIds.Any(id => id != authorId)
        && CheckDmRegex.IsMatch(InvisibleCharRegex.Replace(content, "").Normalize(NormalizationForm.FormKC));

    /// <summary>Edits that keep the content (embed unfurls, pins) need no new moderation pass.</summary>
    internal static bool IsContentEdit(string? contentBefore, string contentAfter)
        => contentBefore == null || contentBefore != contentAfter;

    // One-word spam tracking per user (ported from Node.js bot)
    private readonly ConcurrentDictionary<ulong, DateTime> _oneWordMessageTimes = new();

    // Multi-channel image spam tracking: recent image posts per user across channels.
    // A compromised account typically dumps the same scam image into several channels
    // within a couple of minutes - something a normal user never does.
    private readonly ConcurrentDictionary<ulong, List<ImagePost>> _recentImagePosts = new();

    // How close together image posts must be to count as one burst.
    private static readonly TimeSpan MultiChannelImageWindow = TimeSpan.FromMinutes(2);

    // Extra false-positive guard: only auto-kick when the user posted nothing in the
    // weeks before the burst (throwaway / freshly compromised account pattern).
    private static readonly TimeSpan PriorActivityWindow = TimeSpan.FromDays(14);

    // A single image post used to correlate a burst across channels.
    private readonly record struct ImagePost(ulong ChannelId, ulong ContextChannelId, ulong MessageId, DateTime Time);

    // Exempt roles that bypass one-word spam detection
    private static readonly string[] ExemptRoles = { "669258959495888907", "869942341442600990", "933807456151285770", "893869139129692190", "941738849808298045" };

    // Channel IDs for auto-thread creation (configurable via appsettings)
    private ulong _supportChannelId;
    private ulong _bugReportChannelId;

    // GuildScheduledEvents is in AllUnprivileged but we don't handle those events (Discord.Net warns about it), so drop it.
    // MessageContent is privileged and must be enabled for the application in the developer portal.
    internal const GatewayIntents MainIntents = (GatewayIntents.AllUnprivileged | GatewayIntents.MessageContent) & ~GatewayIntents.GuildScheduledEvents;

    public DiscordHandler(ILogger<DiscordHandler> logger, IConfiguration config, IServiceProvider serviceProvider, ChatService chatService, Persistence persistence, UserInfoUpdater userInfoUpdater, FaqService faqService, IRetainedMessageStore retainedMessages)
    {
        this.logger = logger;
        this.retainedMessages = retainedMessages;
        _config = config;
        _serviceProvider = serviceProvider;
        this.chatService = chatService;
        this.persistence = persistence;
        this.userInfoUpdater = userInfoUpdater;
        this.faqService = faqService;

        // Load auto-thread channel IDs from config
        _supportChannelId = config.GetValue<ulong>("CHANNEL_ID_SUPPORT");
        _bugReportChannelId = config.GetValue<ulong>("CHANNEL_ID_BUGREPORT");

        // Load FAQ data
        var faqPath = config["FAQ_PATH"] ?? "Configuration/faq.json";
        faqService.Load(Path.Combine(AppContext.BaseDirectory, faqPath));
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        client = new DiscordSocketClient(new DiscordSocketConfig
        {
            LogLevel = LogSeverity.Debug,
            GatewayIntents = MainIntents,
            // AlwaysDownloadUsers triggers a member download across every guild on READY,
            // which requires the privileged GuildMembers intent (not enabled) so it throws,
            // and stalls guild availability - causing "Unknown Channel" races on startup.
            // The code never enumerates the member cache, so keep it off.
            AlwaysDownloadUsers = false,
            EnableVoiceDaveEncryption = true
        });
        interactionService = new InteractionService(client.Rest);
        interactionService.Log += Log;
        interactionService.InteractionExecuted += OnInteractionExecuted;
        client.Log += Log;
        client.Ready += Init;
        client.Disconnected += OnDisconnected;
        client.MessageReceived += msg => OnMessageReceived(msg);
        client.MessageUpdated += OnMessageUpdated;
        client.MessageDeleted += OnMessageDeleted;
        client.InteractionCreated += OnInteractionCreated;
        client.JoinedGuild += OnJoinedGuild;
        await client!.LoginAsync(TokenType.Bot, _config["BotToken"]);
        // set intent to receive message
        await client.StartAsync();
        var sub = await chatService.Subscribe(OnMcChatMessage);
        logger.LogInformation("Discord bot starting, waiting for gateway to become ready (not connected yet)");

        await Task.Delay(-1, stoppingToken);
        sub.Unsubscribe();
    }

    public async Task<IEnumerable<IMessage>> GetMessagesFromChannel(ulong channelId, ulong beforeMessageId = 0, int limit = 100)
    {
        if (await client!.GetChannelAsync(channelId) is not IMessageChannel channel)
        {
            logger.LogError("Channel with ID {id} not found", channelId);
            return [];
        }
        if (beforeMessageId != 0)
        {
            return await channel.GetMessagesAsync(beforeMessageId, Direction.Before, limit: limit).FlattenAsync();
        }
        return await channel.GetMessagesAsync(limit: limit).FlattenAsync();
    }

    /// <summary>Messages read for the message cache.</summary>
    /// <param name="Messages">Messages of the page</param>
    /// <param name="OldestId">Oldest id of the page (for paging), 0 when the page was empty</param>
    public record CacheRead(IReadOnlyList<IMessage> Messages, ulong OldestId);

    /// <summary>Reads one page of cache-channel messages through the main client.</summary>
    public async Task<CacheRead> GetCacheMessages(ulong channelId, ulong beforeMessageId = 0, int limit = 100)
    {
        if (await client!.GetChannelAsync(channelId) is not IMessageChannel channel)
        {
            logger.LogError("Channel with ID {id} not found", channelId);
            return new CacheRead([], 0);
        }
        var page = beforeMessageId != 0
            ? channel.GetMessagesAsync(beforeMessageId, Direction.Before, limit: limit)
            : channel.GetMessagesAsync(limit: limit);
        var messages = (await page.FlattenAsync()).ToList();
        return new CacheRead(messages, messages.Count == 0 ? 0 : messages.Min(m => m.Id));
    }

    public async Task<IMessage?> GetMessageFromChannel(ulong channelId, ulong messageId)
    {
        if (await client!.GetChannelAsync(channelId) is not IMessageChannel channel)
        {
            logger.LogError("Channel with ID {id} not found", channelId);
            return null;
        }
        try
        {
            return await channel.GetMessageAsync(messageId);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failed to get message {messageId} from channel {channelId}", messageId, channelId);
            return null;
        }
    }

    public async Task<IReadOnlyList<IMessage>> GetExactEvidenceMessages(ulong guildId, ulong channelId,
        ulong sourceMessageId, ulong recipientId, string sourceKind, ulong afterMessageId, int limit)
    {
        if (client == null || limit is < 1 or > IssueEvidenceService.MaxMessages
            || await client.GetChannelAsync(channelId) is not IMessageChannel channel)
            throw new EvidenceDenied("bound_channel_unavailable");
        if (guildId == 0)
        {
            if (channel is not IDMChannel directMessage || directMessage.Recipient.Id != recipientId)
                throw new EvidenceDenied("bound_dm_recipient_mismatch");
            var directSource = await channel.GetMessageAsync(sourceMessageId);
            var isMirror = sourceKind == "bot-dm-mirror";
            // A bot-authored mirror is authorized purely via the binding (it was created by this
            // code, for this recipient, right before the binding); an operator-authored source
            // still must not be a bot/webhook message.
            if (directSource == null || (!isMirror && (directSource.Author.IsBot || directSource.Author.IsWebhook)))
                throw new EvidenceDenied("bound_dm_source_mismatch");
            var authorized = isMirror
                ? IsExactDirectMessageMirror(channel.Id, directMessage.Recipient.Id, directSource.Id,
                    directSource.Author.Id, client.CurrentUser.Id, channelId, recipientId, sourceMessageId)
                : IsExactDirectMessageEvidence(channel.Id, directMessage.Recipient.Id, directSource.Id,
                    directSource.Author.Id, channelId, recipientId, sourceMessageId);
            if (!authorized)
                throw new EvidenceDenied("bound_dm_source_mismatch");
            return afterMessageId == 0 ? [directSource] : [];
        }
        if (guildId != IssueEvidenceService.CoflnetGuildId)
            throw new EvidenceDenied("bound_guild_mismatch");

        return await ReadGuildEvidence(client, guildId, channelId, sourceMessageId, afterMessageId, limit)
            ?? throw new EvidenceDenied("bound_channel_unavailable");
    }

    /// <summary>Null when <paramref name="reader"/> cannot see the bound channel (e.g. a private thread it is not in).</summary>
    private static async Task<IReadOnlyList<IMessage>?> ReadGuildEvidence(DiscordSocketClient reader, ulong guildId,
        ulong channelId, ulong sourceMessageId, ulong afterMessageId, int limit)
    {
        if (await reader.GetChannelAsync(channelId) is not IMessageChannel channel)
            return null;
        if (channel is not SocketGuildChannel guildChannel || guildChannel.Guild.Id != guildId)
            throw new EvidenceDenied("bound_guild_mismatch");
        var source = await channel.GetMessageAsync(sourceMessageId);
        if (source == null)
            throw new EvidenceDenied("bound_source_message_unavailable");
        var sourceIsInThread = channel is SocketThreadChannel;
        SocketThreadChannel? thread = channel as SocketThreadChannel;
        if (thread == null && await reader.GetChannelAsync(sourceMessageId) is SocketThreadChannel attached
            && IsExactAttachedThread(channelId, sourceMessageId, attached.ParentChannel.Id, attached.Id))
            thread = attached;

        // A normal channel authorizes only the exact source and its attached
        // thread. It never authorizes adjacent channel history. If the command
        // ran inside a thread, only that exact thread is used.
        if (thread == null)
            return afterMessageId == 0 ? [source] : [];
        if (afterMessageId != 0)
        {
            var later = await thread.GetMessagesAsync(afterMessageId, Direction.After, limit).FlattenAsync();
            return later.OrderBy(message => message.Id).Take(limit).ToList();
        }

        var (priorLimit, initialLaterLimit) = EvidenceThreadWindowLimits(limit, sourceIsInThread);
        List<IMessage> prior = priorLimit == 0 ? [] : (await thread.GetMessagesAsync(sourceMessageId, Direction.Before, priorLimit).FlattenAsync())
            .OrderBy(message => message.Id).TakeLast(priorLimit).ToList();
        var laterLimit = initialLaterLimit + (priorLimit - prior.Count);
        List<IMessage> after = laterLimit == 0 ? [] : (await thread.GetMessagesAsync(sourceMessageId, Direction.After, laterLimit).FlattenAsync())
            .OrderBy(message => message.Id).Take(laterLimit).ToList();
        return prior.Concat([source]).Concat(after).OrderBy(message => message.Id).Take(limit).ToList();
    }

    internal static bool IsExactAttachedThread(ulong boundChannelId, ulong sourceMessageId, ulong candidateParentId, ulong candidateThreadId) =>
        candidateParentId == boundChannelId && candidateThreadId == sourceMessageId;

    internal static bool IsExactDirectMessageEvidence(ulong actualChannelId, ulong actualRecipientId, ulong actualSourceId,
        ulong actualSourceAuthorId, ulong boundChannelId, ulong boundRecipientId, ulong boundSourceId) =>
        actualChannelId == boundChannelId && actualRecipientId == boundRecipientId && actualSourceId == boundSourceId
        && actualSourceAuthorId == boundRecipientId;

    // Same shape as IsExactDirectMessageEvidence, but for a bot-authored mirror message: the
    // source must have been authored by the bot itself rather than by the recipient.
    internal static bool IsExactDirectMessageMirror(ulong actualChannelId, ulong actualRecipientId, ulong actualSourceId,
        ulong actualSourceAuthorId, ulong botUserId, ulong boundChannelId, ulong boundRecipientId, ulong boundSourceId) =>
        actualChannelId == boundChannelId && actualRecipientId == boundRecipientId && actualSourceId == boundSourceId
        && actualSourceAuthorId == botUserId;

    private const int MaxMirrorTotalImageBytes = 20 << 20; // Discord's per-message cap is 25 MiB; leave headroom.
    private const int MirrorMessageContentLimit = 2000;

    /// <summary>
    /// Mirrors operator-supplied evidence images into the bot's own DM with <paramref name="userId"/>.
    /// The resulting message is bot-owned and re-readable forever (unlike a pasted CDN link, which
    /// expires), so it can be used as a stable evidence source. Bounds images defensively (count,
    /// per-image size, total size) even though callers are expected to pre-validate; oversized/excess
    /// images are silently dropped and only logged, since this method's return type has no room to
    /// report a skip count back to the caller.
    /// </summary>
    public async Task<IUserMessage?> MirrorIssueEvidence(ulong userId, string content,
        IReadOnlyList<(string Name, byte[] Data, string MediaType)> images)
    {
        if (client == null)
            return null;
        try
        {
            if (await client.GetUserAsync(userId) is not { } user)
                return null;
            var dm = await user.CreateDMChannelAsync();

            var bounded = new List<(string Name, byte[] Data, string MediaType)>();
            long total = 0;
            var skipped = 0;
            foreach (var image in images)
            {
                if (bounded.Count >= GithubCommands.MaxPublicIssueImages || image.Data.Length > GithubCommands.MaxPublicIssueImageBytes
                    || total + image.Data.Length > MaxMirrorTotalImageBytes)
                {
                    skipped++;
                    continue;
                }
                bounded.Add(image);
                total += image.Data.Length;
            }
            if (skipped > 0)
                logger.LogInformation("Skipped {skipped} oversized/excess image(s) while mirroring issue evidence for user {userId}", skipped, userId);

            var text = content.Length > MirrorMessageContentLimit ? content[..MirrorMessageContentLimit] : content;
            if (bounded.Count == 0)
                return await dm.SendMessageAsync(string.IsNullOrEmpty(text) ? "(no additional details provided)" : text);

            var streams = bounded.Select(image => new MemoryStream(image.Data)).ToList();
            try
            {
                var attachments = streams.Zip(bounded, (stream, image) => new FileAttachment(stream, image.Name)).ToList();
                return await dm.SendFilesAsync(attachments, text);
            }
            finally
            {
                foreach (var stream in streams)
                    stream.Dispose();
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to mirror issue evidence into user {userId}'s DM", userId);
            return null;
        }
    }

    internal static (int Prior, int Later) EvidenceThreadWindowLimits(int limit, bool sourceIsInThread)
    {
        if (limit < 1) throw new ArgumentOutOfRangeException(nameof(limit));
        // The source is normally the newest pre-command message. Spend the bounded
        // budget on its preceding thread context, then fill unused capacity later.
        var prior = sourceIsInThread ? limit - 1 : 0;
        return (prior, limit - 1 - prior);
    }

    public bool IsUserInVoiceChannel(ulong userId, ulong channelId)
    {
        return client?.GetChannel(channelId) is SocketVoiceChannel channel
            && channel.ConnectedUsers.Any(user => user.Id == userId);
    }

    public async Task<DiscordVoiceSession?> AnnounceAndMoveAsync(
        ulong userId,
        ulong waitingChannelId,
        ulong privateChannelId,
        ReadOnlyMemory<byte> noticePcm,
        CancellationToken cancellationToken)
    {
        if (client?.GetChannel(waitingChannelId) is not SocketVoiceChannel waitingChannel
            || client.GetChannel(privateChannelId) is not SocketVoiceChannel privateChannel
            || waitingChannel.Guild.Id != privateChannel.Guild.Id
            || privateChannel.ConnectedUsers.Any(user => user.Id != client.CurrentUser.Id)
            || waitingChannel.ConnectedUsers.FirstOrDefault(user => user.Id == userId) is not { } target)
            return null;

        var botPermissions = privateChannel.Guild.CurrentUser.GetPermissions(privateChannel);
        if (!botPermissions.Connect || !botPermissions.Speak)
        {
            logger.LogError("The Discord bot needs Connect and Speak permissions in the private phone channel");
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var waitingAudio = await waitingChannel.ConnectAsync(selfDeaf: false, selfMute: false);
        var moved = false;
        try
        {
            await using (var notice = waitingAudio.CreatePCMStream(
                AudioApplication.Voice,
                bufferMillis: RealtimeVoiceBufferMilliseconds))
            {
                await notice.WriteAsync(noticePcm, cancellationToken);
                await notice.FlushAsync(cancellationToken);
            }

            logger.LogInformation("Waiting for phone-call microphone acknowledgement from Discord user {userId}", userId);
            if (!await WaitForMicrophoneInputAsync(waitingAudio, userId, cancellationToken)
                || !waitingChannel.ConnectedUsers.Any(user => user.Id == userId)
                || privateChannel.ConnectedUsers.Any(user => user.Id != client.CurrentUser.Id))
            {
                logger.LogInformation("Phone-call handoff was not accepted by Discord user {userId}", userId);
                await waitingChannel.DisconnectAsync();
                return null;
            }

            await waitingChannel.Guild.MoveAsync(target, privateChannel);
            moved = true;
            await waitingChannel.DisconnectAsync();
            var privateAudio = await privateChannel.ConnectAsync(selfDeaf: false, selfMute: false);
            return new DiscordVoiceSession(privateAudio, client.CurrentUser.Id);
        }
        catch
        {
            try
            {
                await waitingChannel.DisconnectAsync();
            }
            finally
            {
                if (moved)
                    await waitingChannel.Guild.MoveAsync(target, waitingChannel);
            }
            throw;
        }
    }

    private static async Task<bool> WaitForMicrophoneInputAsync(
        IAudioClient audioClient,
        ulong userId,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(PhoneAcknowledgementTimeout);
        var streamReady = new TaskCompletionSource<AudioInStream>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task StreamCreated(ulong streamUserId, AudioInStream stream)
        {
            if (streamUserId == userId)
                streamReady.TrySetResult(stream);
            return Task.CompletedTask;
        }

        audioClient.StreamCreated += StreamCreated;
        try
        {
            foreach (var stream in audioClient.GetStreams())
                if (stream.Key == userId)
                    streamReady.TrySetResult(stream.Value);

            var input = await streamReady.Task.WaitAsync(timeout.Token);
            var buffer = new byte[3840];
            var received = 0;
            while (received < PhoneAcknowledgementPcmBytes)
            {
                var read = await input.ReadAsync(buffer, timeout.Token);
                if (read == 0)
                    return false;
                received += read;
            }
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            audioClient.StreamCreated -= StreamCreated;
        }
    }

    public async Task EndCallAsync(
        ulong userId,
        ulong privateChannelId,
        ulong waitingChannelId,
        DiscordVoiceSession? session)
    {
        var privateChannel = client?.GetChannel(privateChannelId) as SocketVoiceChannel;
        var waitingChannel = client?.GetChannel(waitingChannelId) as SocketVoiceChannel;
        try
        {
            var guild = privateChannel?.Guild ?? waitingChannel?.Guild;
            if (guild?.GetUser(userId) is { } target && waitingChannel is not null)
            {
                logger.LogInformation("Returning Discord user {userId} to the phone waiting room", userId);
                await guild.MoveAsync(target, waitingChannel);
            }
        }
        finally
        {
            if (privateChannel is not null)
                await privateChannel.DisconnectAsync();
            else if (session is not null)
                await session.AudioClient.StopAsync();
        }
    }

    public async Task NotifyPhoneVoicemailAsync(
        ulong channelId,
        ulong targetUserId,
        PhoneVoicemail voicemail)
    {
        if (client is null || await client.GetChannelAsync(channelId) is not IMessageChannel channel)
        {
            logger.LogWarning("Could not find the configured phone voicemail notification channel");
            return;
        }

        var reason = voicemail.Reason == MissedCallReason.TargetUnavailable
            ? "you were unavailable"
            : "another call was in progress";
        await channel.SendMessageAsync(
            $"<@{targetUserId}> New phone voicemail ({voicemail.DurationSeconds}s, caller `{voicemail.CallerReference}`, {reason}). "
            + "Use `/phone-voicemails` to listen or delete it.");
    }


    private bool OnMcChatMessage(ChatMessage message)
    {
        if (message.ClientName == "cofl-discord")
            return true; // abort self sent messages
        TryRun(async () =>
        {
            var profilePicture = $"https://mc-heads.net/avatar/{message.Uuid}";
            // replace all §[a-f0-9] with empty string
            var messageContent = Regex.Replace(message.Message, "§[a-f0-9r]", "");
            foreach (var target in ChatWebhooks)
            {
                var content = JsonConvert.SerializeObject(new
                {
                    content = messageContent,
                    username = message.Name ?? "user",
                    avatar_url = profilePicture,
                    // prevent mentions
                    allowed_mentions = new
                    {
                        parse = new string[] { }
                    }
                });
                using var client = new HttpClient();
                var response = await client.PostAsync(target, new StringContent(content, Encoding.UTF8, "application/json"));
                if (!response.IsSuccessStatusCode)
                {
                    logger.LogError("Failed to send message to discord");
                }
                logger.LogInformation("Forwarded Minecraft chat message to Discord");
            }
            var account = persistence.GetDiscordAccountInfoByMcUuid(Guid.Parse(message.Uuid));
            if (account == default)
            {
                using var scope = _serviceProvider.CreateScope();
                var updater = scope.ServiceProvider.GetRequiredService<UserInfoUpdater>();
                await updater.UpdateUserDetails(client!, message.Uuid, message.Name ?? "");
            }
        });
        return true;
    }

    private void TryRun(Func<Task> action)
    {
        Task.Run(async () =>
        {
            try
            {
                await action();
            }
            catch (Exception e)
            {
                logger.LogError(e, "Error executing");
            }
        });
    }

    private async Task Init()
    {
        try
        {
            logger.LogInformation("Discord client ready, authenticated as {username}#{discriminator} (id {botId})",
                client!.CurrentUser?.Username, client.CurrentUser?.Discriminator, client.CurrentUser?.Id);
            await RecoverPhoneStateAsync();
            await EnsureInteractionServiceInitialized();
            var guildId = ulong.Parse(_config["GUILD_ID"] ?? throw new Exception("Guild ID not set"));
            var guild = client!.GetGuild(guildId);
            if (guild == null)
            {
                logger.LogError("Guild not found");
                return;
            }
            foreach (var c in guild.Channels.ToList())
            {
                if (c.Name == "in-game-chat")
                {
                    // list webhooks
                    if (await client.GetChannelAsync(c.Id) is not ITextChannel channel)
                    {
                        continue;
                    }

                    var webhooks = await channel.GetWebhooksAsync();
                    if (webhooks.Count == 0)
                    {
                        var webhook = await channel.CreateWebhookAsync("Minecraft Chat");
                        ChatWebhooks.Add($"https://discord.com/api/webhooks/{webhook.Id}/{webhook.Token}");
                    }
                    else
                    {
                        var webhook = webhooks.First();
                        ChatWebhooks.Add($"https://discord.com/api/webhooks/{webhook.Id}/{webhook.Token}");
                    }
                }
            }

            await client.SetActivityAsync(new Game("being developed ...", ActivityType.Watching, ActivityProperties.Embedded, "at hyperspeed"));

            foreach (var item in client.Guilds)
            {
                try
                {
                    logger.LogInformation("Setting up guild integration for guild {guildName} ({guildId})", item.Name, item.Id);
                    await SetupGuildIntegration(item);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Error setting up guild integration for guild {guildId}", item.Id);
                }
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Error during Discord ready initialization - bot may not be fully ready");
        }
        logger.LogInformation("Discord bot ready");
    }

    private async Task RecoverPhoneStateAsync()
    {
        if (Interlocked.Exchange(ref phoneStateRecovered, 1) != 0)
            return;

        var options = _serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<TwilioVoiceOptions>>().Value;
        if (!options.Enabled)
            return;

        try
        {
            await EndCallAsync(options.TargetUserId, options.PrivateVoiceChannelId, options.VoiceChannelId, null);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not recover Discord phone-call state after startup");
        }

        try
        {
            await _serviceProvider.GetRequiredService<TwilioCallGate>().ResetActiveCallAsync();
            logger.LogInformation("Reset phone-call state after startup");
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not reset the active phone-call lease after startup");
        }
    }

    private async Task EnsureInteractionServiceInitialized()
    {
        if (interactionServiceInitialized)
        {
            return;
        }

        await interactionInitializationLock.WaitAsync();
        try
        {
            if (interactionServiceInitialized)
            {
                return;
            }

            if (interactionService == null)
            {
                throw new InvalidOperationException("Interaction service not initialized");
            }

            await interactionService.AddModulesAsync(Assembly.GetExecutingAssembly(), _serviceProvider);
            await interactionService.RegisterCommandsGloballyAsync(true);
            interactionServiceInitialized = true;
        }
        finally
        {
            interactionInitializationLock.Release();
        }
    }

    // Fire and forget: storing must never delay or break moderation. Only ids are logged.
    private void RetainForModeration(SocketMessage msg, bool isUpdate = false)
    {
        if (!retainedMessages.IsEnabled)
            return;
        try
        {
            var retained = BuildRetainedMessage(msg, isUpdate);
            if (retained == null)
                return;
            _ = SaveRetainedMessage(retained);
        }
        catch (System.Exception e)
        {
            logger.LogError(e, "Could not retain message {messageId}", msg.Id);
        }
    }

    private Task OnMessageUpdated(Cacheable<IMessage, ulong> before, SocketMessage after, ISocketMessageChannel channel)
    {
        RetainForModeration(after, isUpdate: true);
        TrackLinkPost(after);
        if (!IsContentEdit(before.HasValue ? before.Value.Content : null, after.Content))
            return Task.CompletedTask;
        return ModerateEditedMessage(after);
    }

    // Scammers edit their message after posting (e.g. to add a ping), so edits get the scam checks too.
    private async Task ModerateEditedMessage(SocketMessage after)
    {
        try
        {
            if (after.Author.IsBot || after.Author.IsWebhook) return;
            var guild = (after.Channel as SocketGuildChannel)?.Guild;
            var edited = new IncomingMessage(after, after.Author, after.Channel, guild, ForgetBotDelete);
            if (!await HandleInviteScam(edited))
                CheckDmLure(edited);
        }
        catch (System.Exception e)
        {
            logger.LogError(e, "Error moderating edited message {messageId}", after.Id);
        }
    }

    private RetainedMessage? BuildRetainedMessage(SocketMessage msg, bool isUpdate)
    {
        var guildId = (msg.Channel as SocketGuildChannel)?.Guild.Id;
        var user = msg as IUserMessage;
        var interactionUserId = user?.InteractionMetadata?.UserId;
        if (isUpdate && !IsNewState(msg, user, interactionUserId != null))
            return null;
        var candidate = MessageRetention.CandidateOf(msg, guildId, client?.CurrentUser?.Id ?? 0, interactionUserId, IsPublicChannel(msg.Channel));
        if (!MessageRetention.ShouldRetain(candidate))
            return null;
        var version = isUpdate ? VersionClock.Next(DateTimeOffset.UtcNow) : RetainedMessage.OriginalVersion;
        return MessageRetention.ToRetained(guildId!.Value, msg.Channel.Id, msg, interactionUserId, version,
            (section, error) => logger.LogWarning("Could not read {section} of message {messageId}: {errorType}", section, msg.Id, error.GetType().Name));
    }

    private static bool IsNewState(SocketMessage msg, IUserMessage? user, bool isInteractionResponse) =>
        MessageRetention.IsCompleteUpdate(msg.Content, msg.Timestamp)
        && MessageRetention.AcceptsUpdate(user?.EditedTimestamp, isInteractionResponse, msg.Flags);

    // Fails closed: anything that cannot be resolved counts as not public.
    private bool IsPublicChannel(ISocketMessageChannel channel) => IsPublicChannel((SocketChannel)channel);

    private bool IsPublicChannel(SocketChannel channel)
    {
        try
        {
            if (channel is SocketThreadChannel thread)
                return thread.Type != ThreadType.PrivateThread && IsPublicChannel(thread.ParentChannel);
            if (channel is not SocketGuildChannel guildChannel)
                return false;
            var everyone = guildChannel.Guild.EveryoneRole;
            var perms = everyone.Permissions;
            var overwrite = guildChannel.GetPermissionOverwrite(everyone);
            return MessageRetention.EveryoneCanRead(guildChannel is SocketVoiceChannel,
                perms.ViewChannel, overwrite?.ViewChannel, perms.Connect, overwrite?.Connect);
        }
        catch (System.Exception e)
        {
            logger.LogWarning(e, "Could not determine visibility of channel {channelId}", channel.Id);
            return false;
        }
    }

    private async Task SaveRetainedMessage(RetainedMessage retained)
    {
        try
        {
            await retainedMessages.SaveAsync(retained);
        }
        catch (System.Exception e)
        {
            logger.LogError(e, "Could not store retained message {messageId} in channel {channelId}", retained.MessageId, retained.ChannelId);
        }
    }

    private async Task OnMessageReceived(SocketMessage msg)
    {
        RetainForModeration(msg);
        TrackLinkPost(msg);
        try
        {
            if (msg.Author.IsBot || msg.Author.IsWebhook) return;
            var guild = (msg.Channel as SocketGuildChannel)?.Guild;
            await OnMessage(new IncomingMessage(msg, msg.Author, msg.Channel, guild, ForgetBotDelete));
        }
        catch (System.Exception e)
        {
            logger.LogError(e, "Error handling message");
        }
    }

    // Commands run detached from OnInteractionCreated (RunMode.Async), so the span is closed
    // by InteractionService.InteractionExecuted which carries the real result.
    private readonly ConcurrentDictionary<ulong, (Activity Activity, InteractionInfo Info)> activeInteractions = new();

    private async Task OnInteractionCreated(SocketInteraction interaction)
    {
        await EnsureInteractionServiceInitialized();
        if (interactionService == null || client == null)
        {
            return;
        }

        var info = BotTelemetry.Describe(interaction);
        var activity = BotTelemetry.StartInteraction(info);
        if (activity != null)
            activeInteractions[interaction.Id] = (activity, info);
        try
        {
            var scope = _serviceProvider.CreateScope();
            var ctx = new SocketInteractionContext(client, interaction);
            var result = await interactionService.ExecuteCommandAsync(ctx, scope.ServiceProvider);
            if (!result.IsSuccess)
                FinishInteraction(interaction.Id, info, result);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Interaction {Kind} {Command} by {UserId} threw before it could run", info.Kind, info.Name, info.UserId);
            if (activeInteractions.TryRemove(interaction.Id, out var entry))
                BotTelemetry.Complete(entry.Activity, new InteractionOutcome(false, "Exception", ex.Message), ex);
            throw;
        }
    }

    private Task OnInteractionExecuted(ICommandInfo? command, IInteractionContext context, global::Discord.Interactions.IResult result)
    {
        var interaction = context.Interaction;
        var info = activeInteractions.TryGetValue(interaction.Id, out var entry)
            ? entry.Info
            : new InteractionInfo(interaction.Id, "interaction", command?.Name ?? "unknown", interaction.User.Id, interaction.GuildId, interaction.ChannelId, []);
        FinishInteraction(interaction.Id, info, result);
        if (!result.IsSuccess && result is ExecuteResult { Exception: not null })
            return NotifyUserOfFailure(interaction, info);
        return Task.CompletedTask;
    }

    private async Task NotifyUserOfFailure(IDiscordInteraction interaction, InteractionInfo info)
    {
        try
        {
            var embed = new EmbedBuilder()
                .WithTitle("Error")
                .WithDescription("Something went wrong while running this command, please try again later")
                .WithColor(Color.Red)
                .Build();
            if (interaction.HasResponded)
                await interaction.ModifyOriginalResponseAsync(msg => msg.Embed = embed);
            else
                await interaction.RespondAsync(embed: embed, ephemeral: true);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Could not tell user {UserId} that {Command} failed", info.UserId, info.Name);
        }
    }

    private void FinishInteraction(ulong interactionId, InteractionInfo info, global::Discord.Interactions.IResult result)
    {
        var outcome = BotTelemetry.Describe(result);
        if (!outcome.Success)
        {
            // precondition failures (missing role, ...) used to vanish silently
            logger.LogWarning("Interaction {Kind} {Command} by {UserId} in guild {GuildId} channel {ChannelId} failed: {Error} {Reason}",
                info.Kind, info.Name, info.UserId, info.GuildId, info.ChannelId, outcome.Status, outcome.Reason);
        }
        else
        {
            logger.LogInformation("Interaction {Kind} {Command} by {UserId} completed", info.Kind, info.Name, info.UserId);
        }
        if (activeInteractions.TryRemove(interactionId, out var entry))
            BotTelemetry.Complete(entry.Activity, outcome, result is ExecuteResult executeResult ? executeResult.Exception : null);
    }

    private async Task OnJoinedGuild(SocketGuild guild)
    {
        try
        {
            await EnsureInteractionServiceInitialized();
            logger.LogInformation("Joined new guild: {guildName} ({guildId})", guild.Name, guild.Id);
            await SetupGuildIntegration(guild);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error handling guild join for guild {guildId}", guild.Id);
        }
    }

    private async Task SetupGuildIntegration(SocketGuild guild)
    {
        if (interactionService == null)
        {
            return;
        }

        await interactionService.RemoveModulesFromGuildAsync(guild.Id, interactionService.Modules.ToArray());

        // Find or create in-game-chat webhook for the new server
        var chatChannel = guild.Channels.FirstOrDefault(c => c.Name == "in-game-chat") as ITextChannel;
        if (chatChannel != null)
        {
            var webhooks = await chatChannel.GetWebhooksAsync();
            if (webhooks.Count == 0)
            {
                var webhook = await chatChannel.CreateWebhookAsync("Minecraft Chat");
                ChatWebhooks.Add($"https://discord.com/api/webhooks/{webhook.Id}/{webhook.Token}");
            }
            else
            {
                var webhook = webhooks.First();
                ChatWebhooks.Add($"https://discord.com/api/webhooks/{webhook.Id}/{webhook.Token}");
            }
            logger.LogInformation("Set up in-game-chat webhook for guild {guildId}", guild.Id);
        }
    }

    private Task Log(LogMessage message)
    {
        DiscordLogForwarder.Forward(logger, message);
        return Task.CompletedTask;
    }

    private Task OnDisconnected(Exception ex)
    {
        if (ex == null)
        {
            logger.LogWarning("Discord gateway disconnected (no exception). Waiting for reconnect...");
        }
        else
        {
            logger.LogError(ex, "Discord gateway disconnected with an error - this may prevent the bot from becoming ready");
        }
        return Task.CompletedTask;
    }

    private async Task OnMessage(IncomingMessage msg)
    {
        // ignore messages from bots and webhooks
        if (msg.Author.IsBot || msg.Author.IsWebhook) return;
        var channelName = msg.ChannelName;

        if (await HandleInviteScam(msg))
            return;

        if (MessageController.IsConfiguredCacheChannel(msg.Channel.Id))
        {
            var mentionedUsers = msg.MentionedUsers.ToDictionary(u => u.Id, u => u.Username);
            await persistence.SaveDiscordMessage(MessageController.MapMessage(msg.Source, mentionedUsers));
        }

        CheckDmLure(msg);

        // Detect a compromised account dumping images into multiple channels in fast succession.
        if (await HandleMultiChannelImageSpam(msg))
            return;

        if (msg.Guild is SocketGuild guild
            && msg.Author is IGuildUser compromisedGuildUser
            && IsBroWithFourImages(msg))
        {
            var hasMessageInLast24Hours = await UserHasRecentMessageInGuild(guild, msg.Author.Id, DateTimeOffset.UtcNow.AddHours(-24), msg.Id);
            logger.LogWarning("Detected likely compromised account pattern from user {userId} ({userName}): 'bro' with 4 images. Has recent activity: {hasRecent}",
                msg.Author.Id, msg.Author.Username, hasMessageInLast24Hours);

            // Always delete the message regardless of recent history
            try
            {
                await msg.DeleteAsync();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to delete suspicious compromised-account message {messageId}", msg.Id);
            }

            // Only kick and DM if the user had no prior activity (avoids false positives)
            if (!hasMessageInLast24Hours)
            {
                try
                {
                    await msg.Author.SendMessageAsync(
                        "Your account appears to have been compromised. We removed a suspicious message and kicked you for safety. " +
                        "You can join back any time using the invite at https://sky.coflnet.com");
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Could not send compromised-account DM to user {userId}", msg.Author.Id);
                }

                try
                {
                    await compromisedGuildUser.KickAsync("Likely compromised account: 'bro' + 4 images + no message activity in 24h");
                    logger.LogInformation("Kicked user {userId} for likely compromised-account behavior", msg.Author.Id);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Failed to kick likely compromised user {userId}", msg.Author.Id);
                }
            }

            return;
        }
        
        // Check for suspicious hacked account messages: empty content + 4 image attachments
        if (string.IsNullOrWhiteSpace(msg.Content) && msg.Attachments.Count == 4)
        {
            // Check if all attachments are images
            bool allImages = msg.Attachments.All(att => 
                att.ContentType?.StartsWith("image/") == true);
            
            if (allImages)
            {
                logger.LogWarning("Detected suspicious message from user {userId} ({userName}) with 4 image attachments and no text content. Scheduling for deletion.", 
                    msg.Author.Id, msg.Author.Username);
                
                // Schedule deletion after 5 minutes
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await msg.DeleteAsync();
                        logger.LogInformation("Deleted suspicious message {messageId} from user {userId}", msg.Id, msg.Author.Id);
                        
                        // Optionally timeout the user
                        if (msg.Author is IGuildUser guildUser)
                        {
                            await guildUser.SetTimeOutAsync(TimeSpan.FromHours(1));
                            await msg.Author.SendMessageAsync(
                                "Your account appears to have been compromised. A message with only images was detected and removed. " +
                                "Please secure your account immediately. You have been timed out for 1 hour.");
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Failed to delete suspicious message {messageId}", msg.Id);
                    }
                });
                return;
            }
        }
        
        // #6: Nitro scam link detection (ported from Node.js bot)
        if (IsNitroScamLink(msg.Content))
        {
            logger.LogInformation("Deleted nitro scam link message {messageId} from {userId} in {channelId}",
                msg.Id, msg.Author.Id, msg.Channel.Id);
            await msg.DeleteAsync();
            return;
        }

        // #11: One-word message spam detection (ported from Node.js bot)
        if (CheckOneWordSpam(msg))
            return;

        if (msg.Content.Contains("steamcommunity.com"))
        {
            // delete steam links
            await msg.DeleteAsync();
            if (msg.Author is IGuildUser steamUser)
            {
                await steamUser.SetTimeOutAsync(TimeSpan.FromHours(1));
                var serverName = msg.Guild?.Name ?? "Coflnet";
                await msg.Author.SendMessageAsync($"You posted a steam link (probably got hacked). Please secure your account. We timed you out for 1 hour on {serverName}");
                return;
            }
            await msg.Author.SendMessageAsync("You posted a scam link (probably got hacked). Please secure your account. You can rejoin Coflnet discord in 10 minutes via the link on https://sky.coflnet.com");
            var kickTask = (msg.Author as IGuildUser)?.KickAsync();
            if (kickTask != null)
                await kickTask;
            return;
        }
        if (msg.Content.Contains("@everyone"))
        {
            await msg.DeleteAsync();
            if (msg.Author is IGuildUser guildUser)
            {
                await guildUser.SetTimeOutAsync(TimeSpan.FromHours(1));
                await msg.Author.SendMessageAsync("You have been timed out for 1 hour for using @everyone");
            }
            return;
        }

        // #8: Auto-thread creation for support, bug report, and suggestions channels (ported from Node.js bot)
        if (CheckAutoThreadCreation(msg))
            return;

        if (channelName == "in-game-chat")
        {
            await HandleInGameChat(msg);
            return;
        }
        if (QuickResponses.ContainsKey(msg.Content))
        {
            var responses = QuickResponses[msg.Content];
            await msg.Channel.SendMessageAsync(string.Join("\n", responses), messageReference: msg.Reference);
            await msg.DeleteAsync(new() { AuditLogReason = "Quick response" });
            return;
        }

        // #7: FAQ auto-reply (ported from Node.js bot answer.json)
        var faqAnswer = faqService.GetResponse(msg.Content);
        if (faqAnswer != null)
        {
            await msg.Channel.SendMessageAsync(faqAnswer, messageReference: msg.Reference);
        }
    }

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".tiff" };

    private static bool IsImageAttachment(IAttachment att)
    {
        if (att.ContentType?.StartsWith("image/") == true)
            return true;
        var ext = Path.GetExtension(att.Filename);
        return !string.IsNullOrEmpty(ext) && ImageExtensions.Contains(ext);
    }

    private static bool IsBroWithFourImages(IncomingMessage msg)
    {
        return string.Equals(msg.Content.Trim(), "bro", StringComparison.OrdinalIgnoreCase)
            && msg.Attachments.Count == 4
            && msg.Attachments.All(IsImageAttachment);
    }

    /// <summary>
    /// Detects and mitigates the "compromised account" pattern where a user uploads image
    /// posts into multiple channels within a short window. Since the image is re-uploaded
    /// per channel the attachment URLs differ, so detection relies purely on the same user
    /// posting images in 2+ distinct channels in fast succession. Auto-kick is additionally
    /// gated on the user having no message history in the weeks prior, to avoid false
    /// positives on genuinely active members.
    /// </summary>
    /// <returns>true if the message was handled (and processing should stop).</returns>
    private async Task<bool> HandleMultiChannelImageSpam(IncomingMessage msg)
    {
        if (msg.Guild is not SocketGuild guild
            || msg.Author is not IGuildUser guildUser)
            return false;

        var burst = TrackMultiChannelImagePosts(msg);
        if (burst == null)
            return false; // no image, or not yet spread across multiple channels

        var burstStart = burst.Min(p => p.Time);
        var burstIds = burst.Select(p => p.MessageId).ToHashSet();
        var channelCount = burst.Select(p => p.ContextChannelId).Distinct().Count();

        // Stop tracking immediately so a late straggler from the same burst doesn't
        // re-trigger the whole flow (double kick / DM).
        _recentImagePosts.TryRemove(msg.Author.Id, out _);

        // Check for any activity in the weeks before the burst started. Bounding the scan
        // by burstStart means the burst messages themselves don't count as "prior activity".
        bool hasPriorActivity;
        try
        {
            hasPriorActivity = await UserHasMessageInWindow(
                guild, msg.Author.Id,
                DateTimeOffset.UtcNow - PriorActivityWindow,
                burstStart,
                burstIds);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to check prior activity for user {userId}; treating as none", msg.Author.Id);
            hasPriorActivity = false;
        }

        logger.LogWarning("Detected multi-channel image spam from user {userId} ({userName}): images in {channelCount} channels within {window}. Has prior activity: {hasPrior}",
            msg.Author.Id, msg.Author.Username, channelCount, MultiChannelImageWindow, hasPriorActivity);

        // Always remove the offending messages across every channel of the burst.
        foreach (var post in burst)
            await TryDeleteMessage(post.ChannelId, post.MessageId);

        // Only kick when there's no prior history (compromised/throwaway account).
        if (!hasPriorActivity)
        {
            try
            {
                await msg.Author.SendMessageAsync(
                    "Your account appears to have been compromised. We removed image spam posted across several channels and kicked you for safety. " +
                    "Please secure your account. You can rejoin any time using the invite at https://sky.coflnet.com");
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not send multi-channel image spam DM to user {userId}", msg.Author.Id);
            }

            try
            {
                await guildUser.KickAsync($"Likely compromised account: image spam across {channelCount} channels + no prior message activity");
                logger.LogInformation("Kicked user {userId} for multi-channel image spam", msg.Author.Id);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to kick user {userId} for multi-channel image spam", msg.Author.Id);
            }
        }

        return true;
    }

    /// <summary>
    /// Records this message as an image post for its author and returns the current burst
    /// (all image posts within <see cref="MultiChannelImageWindow"/>) when it spans 2+
    /// distinct channels, otherwise null.
    /// </summary>
    private List<ImagePost>? TrackMultiChannelImagePosts(IncomingMessage msg)
    {
        if (msg.Attachments.Count == 0 || !msg.Attachments.Any(IsImageAttachment))
            return null;

        var now = DateTime.UtcNow;
        // A thread is part of its parent channel for spam detection. In particular,
        // continuing an auto-created bug report thread is not cross-channel posting.
        var contextChannelId = msg.ContextChannelId;
        var post = new ImagePost(msg.Channel.Id, contextChannelId, msg.Id, now);
        var list = _recentImagePosts.GetOrAdd(msg.Author.Id, _ => new List<ImagePost>());

        List<ImagePost> snapshot;
        lock (list)
        {
            list.RemoveAll(p => now - p.Time > MultiChannelImageWindow);
            list.Add(post);
            snapshot = list.ToList();
        }

        var distinctChannels = snapshot.Select(p => p.ContextChannelId).Distinct().Count();
        return distinctChannels >= 2 ? snapshot : null;
    }

    private async Task TryDeleteMessage(ulong channelId, ulong messageId)
    {
        try
        {
            ForgetBotDelete(messageId);
            if (await client!.GetChannelAsync(channelId) is IMessageChannel channel)
                await channel.DeleteMessageAsync(messageId);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to delete message {messageId} in channel {channelId}", messageId, channelId);
        }
    }

    private readonly SelfDeletedLinkTracker selfDeleteTracker = new();
    private readonly ModeratorDeleteLedger moderatorDeletes = new();
    private readonly ConcurrentDictionary<ulong, SemaphoreSlim> auditLocks = new();
    // Audit log entries can lag far behind the gateway event, so decide late.
    internal static readonly TimeSpan DecisionDelay = TimeSpan.FromMinutes(2);
    private const int AuditLogPageSize = 100;

    private static readonly Regex UrlRegex = new(@"(?:https?://|www\.)[^\s<>()""]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex BareInviteRegex = new(@"discord(?:app)?\.(?:gg|com/invite)/?([a-z0-9-]*)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly string[] TrustedHosts =
        ["coflnet.com", "hypixel.net", "tenor.com", "giphy.com", "media.discordapp.net", "cdn.discordapp.com"];
    private static readonly string[] MessageLinkHosts = ["discord.com", "discordapp.com", "ptb.discord.com", "canary.discord.com"];

    /// <summary>True when the content has a link that is not only to trusted hosts or discord message links.</summary>
    internal static bool HasUntrustedLink(string? content)
    {
        if (string.IsNullOrEmpty(content))
            return false;
        if (HasObfuscatedLink(content) || UrlRegex.Matches(content).Any(m => !IsTrustedUrl(m.Value)))
            return true;
        return BareInviteRegex.IsMatch(UrlRegex.Replace(content, " "));
    }

    /// <summary>Lowercase urls and invite targets of the content, to tell a typo fix from a repost of the same link.</summary>
    internal static HashSet<string> ExtractLinks(string? content)
    {
        var links = new HashSet<string>();
        if (string.IsNullOrEmpty(content))
            return links;
        foreach (Match m in UrlRegex.Matches(content))
            links.Add(m.Value.TrimEnd('.', ',', ';', '!', '?').ToLowerInvariant());
        foreach (Match m in BareInviteRegex.Matches(content))
            links.Add("discord.gg/" + m.Groups[1].Value.ToLowerInvariant());
        if (links.Count == 0 && HasObfuscatedLink(content))
            links.Add(CollapseSplitLink(content).ToLowerInvariant());
        return links;
    }

    private static bool IsTrustedUrl(string url)
    {
        var parsed = url.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + url : url;
        if (!Uri.TryCreate(parsed, UriKind.Absolute, out var uri))
            return false;
        var host = uri.Host.ToLowerInvariant();
        if (TrustedHosts.Any(t => host == t || host.EndsWith("." + t)))
            return true;
        return MessageLinkHosts.Contains(host) && uri.AbsolutePath.StartsWith("/channels/", StringComparison.OrdinalIgnoreCase);
    }

    private void TrackLinkPost(SocketMessage msg)
    {
        if (msg.Author.IsBot || msg.Author.IsWebhook)
            return;
        if ((msg.Channel as SocketGuildChannel)?.Guild is not { } guild || !IsInviteScamGuild(guild.Id))
            return;
        if (!HasUntrustedLink(msg.Content))
            return;
        selfDeleteTracker.RecordLinkPost(guild.Id, msg.Channel.Id, msg.Id, msg.Author.Id, msg.Timestamp, ExtractLinks(msg.Content));
    }

    private void ForgetBotDelete(ulong messageId) => selfDeleteTracker.Forget(messageId, DateTimeOffset.UtcNow);

    // Offloaded so the gateway thread is never blocked by the long audit log wait or REST calls.
    private Task OnMessageDeleted(Cacheable<IMessage, ulong> message, Cacheable<IMessageChannel, ulong> channel)
    {
        var deletedAt = DateTimeOffset.UtcNow;
        if (!selfDeleteTracker.TryTakePost(message.Id, deletedAt, out var post))
            return Task.CompletedTask;
        _ = Task.Run(() => HandleLinkPostDeleted(post, deletedAt));
        return Task.CompletedTask;
    }

    private async Task HandleLinkPostDeleted(TrackedPost post, DateTimeOffset deletedAt)
    {
        try
        {
            await Task.Delay(DecisionDelay);
            var gate = auditLocks.GetOrAdd(post.GuildId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync();
            try
            {
                await DecideSelfDelete(post, deletedAt);
            }
            finally
            {
                gate.Release();
            }
        }
        catch (Exception e)
        {
            logger.LogError(e, "Error handling deleted link message {messageId}", post.MessageId);
        }
    }

    // Runs under the per-guild lock.
    private async Task DecideSelfDelete(TrackedPost post, DateTimeOffset deletedAt)
    {
        if (!await ObserveAuditLog(post.GuildId))
            return;
        if (moderatorDeletes.WasModeratedSince(post.GuildId, post.AuthorId, deletedAt - SelfDeletedLinkTracker.DeleteWindow))
        {
            selfDeleteTracker.ClearUser(post.GuildId, post.AuthorId);
            return;
        }
        if (selfDeleteTracker.IsTypoRepost(post, deletedAt))
            return;
        var count = selfDeleteTracker.RecordSelfDelete(post.GuildId, post.AuthorId, deletedAt);
        logger.LogInformation("Counted self-deleted link message {messageId} of user {userId} in channel {channelId} ({count} in the last hour)",
            post.MessageId, post.AuthorId, post.ChannelId, count);
        if (count >= SelfDeletedLinkTracker.BanThreshold)
            await BanIfStillSelfDeleting(post);
    }

    private async Task BanIfStillSelfDeleting(TrackedPost post)
    {
        if (!await ObserveAuditLog(post.GuildId))
            return;
        var first = selfDeleteTracker.FirstSelfDeleteAt(post.GuildId, post.AuthorId) ?? DateTimeOffset.UtcNow;
        if (!moderatorDeletes.WasModeratedSince(post.GuildId, post.AuthorId, first - SelfDeletedLinkTracker.DeleteWindow))
            await BanSelfDeletingScammer(post);
        selfDeleteTracker.ClearUser(post.GuildId, post.AuthorId);
    }

    /// <returns>false when the audit log could not be read, the caller must then not count or ban.</returns>
    private async Task<bool> ObserveAuditLog(ulong guildId)
    {
        var entries = await FetchDeleteAuditEntries(guildId);
        if (entries == null)
            return false;
        moderatorDeletes.Observe(guildId, entries, DateTimeOffset.UtcNow);
        return true;
    }

    private async Task<List<DeleteAuditEntry>?> FetchDeleteAuditEntries(ulong guildId)
    {
        try
        {
            var guild = client!.GetGuild(guildId);
            var logs = await guild.GetAuditLogsAsync(AuditLogPageSize, actionType: ActionType.MessageDeleted).FlattenAsync();
            return logs.Select(ToDeleteAuditEntry).OfType<DeleteAuditEntry>().ToList();
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Could not read the audit log of guild {guildId}, not counting the delete (View Audit Log permission missing?)", guildId);
            return null;
        }
    }

    private static DeleteAuditEntry? ToDeleteAuditEntry(IAuditLogEntry entry)
        => entry.Data is Discord.Rest.MessageDeleteAuditLogData data
            ? DeleteAuditEntry.Create(entry.Id, data.Target?.Id, data.MessageCount)
            : null;

    private async Task BanSelfDeletingScammer(TrackedPost post)
    {
        var member = await TryGetFreshMember(post.GuildId, post.AuthorId);
        var guild = client!.GetGuild(post.GuildId);
        if (member == null || IsProtectedMember(guild.OwnerId, member.Id, member.RoleIds, member.GuildPermissions))
            return;
        await TryNotifyBeforeBan(member);
        await member.BanAsync(1, "Auto-ban: posted and deleted 3+ links within an hour (scam pattern)");
        logger.LogInformation("Banned user {userId} in guild {guildId} for repeatedly deleting their own link messages", post.AuthorId, post.GuildId);
    }

    // Generic on purpose: naming the rule that triggered would help scammers avoid it.
    internal const string BanNoticeText =
        "You have been banned from the Coflnet Discord server because your account posted scam messages. "
        + "If your account was compromised, secure it first: change your password, enable two-factor authentication "
        + "and remove unknown authorized apps and devices. Then send a DM (or friend request) to ekwav on Discord "
        + "to ask for an unban.";

    private static readonly TimeSpan BanNoticeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// DMs the unban instructions. Must run before the ban: afterwards the bot usually shares no server
    /// with the user and Discord rejects the DM. A failed DM never blocks the ban.
    /// </summary>
    private async Task TryNotifyBeforeBan(IUser user)
    {
        try
        {
            await user.SendMessageAsync(BanNoticeText).WaitAsync(BanNoticeTimeout);
        }
        catch (Exception e)
        {
            logger.LogInformation("Could not DM the ban notice to user {userId}: {error}", user.Id, e.Message);
        }
    }

    private readonly InviteScamGuard inviteScamGuard = new();

    internal static bool IsInviteScamGuild(ulong guildId) => guildId == IssueEvidenceService.CoflnetGuildId;

    /// <summary>
    /// Bans accounts posting the "0P£N-A-TlCk£T" / ".com/invite/complaint" scam (see <see cref="ShouldBanInviteScam"/>).
    /// </summary>
    /// <returns>true if the message was handled (and processing should stop).</returns>
    private async Task<bool> HandleInviteScam(IncomingMessage msg)
    {
        if (msg.Guild is not SocketGuild guild
            || !IsInviteScamGuild(guild.Id)
            || !IsInviteScamCandidate(msg.Content))
            return false;

        var userId = msg.Author.Id;
        if (!inviteScamGuard.TryEnter(guild.Id, userId, DateTimeOffset.UtcNow))
            return true;

        var member = await TryGetFreshMember(guild.Id, userId);
        var isProtected = member != null
            && IsProtectedMember(guild.OwnerId, member.Id, member.RoleIds, member.GuildPermissions);
        if (member == null
            || isProtected
            || !ShouldBanInviteScam(msg.Content, member.JoinedAt, DateTimeOffset.UtcNow))
        {
            logger.LogInformation("Invite scam signal from user {userId} in guild {guildId} did not qualify for a ban (member found: {found}, joined: {joinedAt})",
                userId, guild.Id, member != null, member?.JoinedAt);
            inviteScamGuard.Clear(guild.Id, userId);
            return await DeleteBadLinkMessage(msg, member, isProtected);
        }

        await BanInviteScammer(msg, member);
        return true;
    }

    // Blacklisted links, and look-alike dots nobody types by accident: remove the message even when it is not ban-worthy.
    private async Task<bool> DeleteBadLinkMessage(IncomingMessage msg, IGuildUser? member, bool isProtected)
    {
        if (member == null || isProtected || !(HasObfuscatedLink(msg.Content) || HasBlacklistedLink(msg.Content)))
            return false;
        logger.LogInformation("Deleting message {messageId} of user {userId} with a blacklisted or obfuscated link", msg.Id, member.Id);
        await TryDeleteMessage(msg.Channel.Id, msg.Id);
        return true;
    }

    internal static bool IsProtectedMember(ulong ownerId, ulong userId, IEnumerable<ulong> roleIds, GuildPermissions perms)
    {
        if (ownerId == userId || roleIds.Any(r => ExemptRoles.Contains(r.ToString())))
            return true;
        return perms.Administrator || perms.ManageGuild || perms.ManageMessages || perms.BanMembers
            || perms.KickMembers || perms.ModerateMembers || perms.ManageRoles || perms.ManageChannels;
    }

    // Cached members can be stale or partial (old join date after a rejoin, missing roles), so decide on fresh data only.
    private async Task<IGuildUser?> TryGetFreshMember(ulong guildId, ulong userId)
    {
        try
        {
            var member = await client!.Rest.GetGuildUserAsync(guildId, userId);
            if (member == null)
                logger.LogWarning("Fresh member lookup for user {userId} in guild {guildId} returned nothing, not banning", userId, guildId);
            return member;
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Could not look up user {userId} in guild {guildId}, not banning", userId, guildId);
            return null;
        }
    }

    private async Task BanInviteScammer(IncomingMessage msg, IGuildUser user)
    {
        try
        {
            await TryNotifyBeforeBan(user);
            await user.BanAsync(1, "Auto-ban: fake support / ticket scam (invite or app link)");
            logger.LogInformation("Banned user {userId} in guild {guildId} for the invite/complaint scam", user.Id, user.GuildId);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failed to ban invite scam user {userId} in guild {guildId}", user.Id, user.GuildId);
            inviteScamGuard.Clear(user.GuildId, user.Id);
            await TryDeleteMessage(msg.Channel.Id, msg.Id);
        }
    }

    private readonly InviteScamGuard dmLureGuard = new();

    // Detached: the history scan takes many REST calls and must not block the gateway.
    private void CheckDmLure(IncomingMessage msg)
    {
        if (msg.Guild is not SocketGuild guild
            || !IsInviteScamGuild(guild.Id)
            || !IsDmLure(msg.Content, msg.Author.Id, msg.MentionedUsers.Select(u => u.Id))
            || !dmLureGuard.TryEnter(guild.Id, msg.Author.Id, DateTimeOffset.UtcNow))
            return;
        _ = Task.Run(() => BanDmLureWithoutHistory(msg, guild));
    }

    private async Task BanDmLureWithoutHistory(IncomingMessage msg, SocketGuild guild)
    {
        var userId = msg.Author.Id;
        try
        {
            var member = await TryGetFreshMember(guild.Id, userId);
            if (member == null)
            {
                dmLureGuard.Clear(guild.Id, userId);
                return;
            }
            // The guard stays for these, so repeating the phrase does not repeat the scan.
            if (IsProtectedMember(guild.OwnerId, member.Id, member.RoleIds, member.GuildPermissions))
                return;
            var sentAt = msg.Source.Timestamp;
            // Nothing to find before the join, which keeps the scan short and complete for new members.
            var since = sentAt - PriorActivityWindow;
            if (member.JoinedAt > since)
                since = member.JoinedAt.Value;
            if (await UserHasMessageInWindow(guild, userId, since, sentAt, new HashSet<ulong> { msg.Id }, strict: true))
                return;
            await BanDmLureSender(msg, member);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Could not check DM lure message {messageId} of user {userId}, not banning", msg.Id, userId);
            dmLureGuard.Clear(guild.Id, userId);
        }
    }

    private async Task BanDmLureSender(IncomingMessage msg, IGuildUser user)
    {
        try
        {
            await TryNotifyBeforeBan(user);
            await user.BanAsync(1, "Auto-ban: 'check DM' lure without earlier messages (scam pattern)");
            logger.LogInformation("Banned user {userId} in guild {guildId} for a DM lure", user.Id, user.GuildId);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failed to ban DM lure user {userId} in guild {guildId}", user.Id, user.GuildId);
            dmLureGuard.Clear(user.GuildId, user.Id);
            await TryDeleteMessage(msg.Channel.Id, msg.Id);
        }
    }

    // #11: One-word spam detection (ported from Node.js bot)
    private bool CheckOneWordSpam(IncomingMessage msg)
    {
        // Only moderate one-word spam on this specific guild
        var guildUser = msg.Author as IGuildUser;
        if (guildUser == null || guildUser.GuildId != 267680588666896385)
            return false;

        var words = msg.Content.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length != 1 || words[0].Length == 0)
            return false;

        // Allow URLs through
        if (IsValidHttpUrl(words[0]))
            return false;

        // Check if user has an exempt role
        foreach (var roleId in guildUser.RoleIds)
        {
            if (ExemptRoles.Contains(roleId.ToString()))
                return false;
        }

        // Check if this user sent a one-word message within the last 10 seconds
        var now = DateTime.UtcNow;
        if (_oneWordMessageTimes.TryGetValue(msg.Author.Id, out var lastTime)
            && (now - lastTime).TotalMilliseconds < 10000)
        {
            // Delete and warn
            _ = Task.Run(async () =>
            {
                await msg.DeleteAsync();
                try
                {
                    await msg.Author.SendMessageAsync(
                        "Your message was deleted due to one word message spamming. Please do not send 1 word messages");
                }
                catch
                {
                    var sentMessage = await msg.Channel.SendMessageAsync(
                        $"<@{msg.Author.Id}>, your message was deleted due to one word message spamming. Please do not send 1 word messages");
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(5000);
                        await sentMessage.DeleteAsync();
                    });
                }
            });
            return true;
        }

        _oneWordMessageTimes[msg.Author.Id] = now;
        return false;
    }

    private static bool IsValidHttpUrl(string text)
    {
        return Uri.TryCreate(text, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    // #8: Auto-thread creation for support, bug report, and suggestions channels (ported from Node.js bot)
    private bool CheckAutoThreadCreation(IncomingMessage msg)
    {
        var channelId = msg.Channel.Id;

        if (channelId == _supportChannelId)
        {
            CreateAnswerThread(msg, "Support Help", "Needed a separate thread for moderation", thread =>
            {
                SendFaqAnswer(thread, msg.Content);
                thread.SendMessageAsync("Please provide as much information as possible so its easier to help you.\nA new support ticket was made <@&1057620211005661204>");
            });
            return true;
        }

        if (channelId == _bugReportChannelId)
        {
            CreateAnswerThread(msg, $" {msg.Author.Username} Bug Help", "help with bug", thread =>
            {
                thread.SendMessageAsync("Thank you for making a ticket\nPlease state the below\n- What you did\n- What you intended to do\n- what happened (even better if you take a screenshot/video of it)\n- What you expected");
                SendFaqAnswer(thread, msg.Content);

                _ = Task.Run(async () =>
                {
                    await Task.Delay(15000);
                    await thread.SendMessageAsync("If you use the mod please also use `/cofl report (optional message)` to easily create a report and copy the id you get into this thread");
                    await Task.Delay(25000);
                    await thread.SendMessageAsync("Try to be as precise and complete as possible. (Its faster to read some duplicate text than to ask you something)");
                });
            });
            return true;
        }

        return false;
    }

    private void CreateAnswerThread(IncomingMessage msg, string name, string _reason, Action<IThreadChannel> callback)
    {
        if (msg.Channel is not ITextChannel textChannel)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                var thread = await textChannel.CreateThreadAsync(
                    name,
                    autoArchiveDuration: ThreadArchiveDuration.OneWeek,
                    message: await msg.GetMessageAsync());
                callback(thread);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to create auto-thread for message {messageId}", msg.Id);
            }
        });
    }

    private void SendFaqAnswer(IThreadChannel thread, string text)
    {
        var answer = faqService.GetResponse(text);
        if (answer != null)
        {
            _ = thread.SendMessageAsync(answer);
        }
    }

    /// <summary>
    /// Scans recent channel history for any message from <paramref name="userId"/> with a
    /// timestamp in [after, before), ignoring the given message ids. Used to tell a freshly
    /// compromised account (no prior history) apart from an active member.
    /// <paramref name="strict"/> is for callers that ban: join notices and other system messages do not
    /// count, and a scan that fails (except for missing access) or hits the page limit throws instead
    /// of reporting "no history".
    /// </summary>
    private async Task<bool> UserHasMessageInWindow(SocketGuild guild, ulong userId, DateTimeOffset after, DateTimeOffset before, ISet<ulong> excludeMessageIds, bool strict = false)
    {
        foreach (var textChannel in guild.TextChannels)
        {
            ulong beforeMessageId = 0;
            int page;
            for (page = 0; page < 20; page++)
            {
                List<IMessage> batch;
                try
                {
                    batch = beforeMessageId == 0
                        ? (await textChannel.GetMessagesAsync(limit: 100).FlattenAsync()).ToList()
                        : (await textChannel.GetMessagesAsync(beforeMessageId, Direction.Before, 100).FlattenAsync()).ToList();
                }
                catch (Exception ex) when (!strict
                    || ex is global::Discord.Net.HttpException { HttpCode: System.Net.HttpStatusCode.Forbidden })
                {
                    logger.LogDebug(ex, "Skipping channel {channelId} while scanning history for user {userId}", textChannel.Id, userId);
                    break;
                }

                if (batch.Count == 0)
                    break;

                if (batch.Any(m => m.Author.Id == userId
                    && (!strict || m is IUserMessage)
                    && !excludeMessageIds.Contains(m.Id)
                    && m.Timestamp >= after && m.Timestamp < before))
                    return true;

                var oldestTimestamp = batch.Min(m => m.Timestamp);
                if (oldestTimestamp < after)
                    break;

                beforeMessageId = batch.Min(m => m.Id);
            }

            if (strict && page == 20)
                throw new InvalidOperationException($"Channel {textChannel.Id} has too many messages to scan them all");
        }

        return false;
    }

    private async Task<bool> UserHasRecentMessageInGuild(SocketGuild guild, ulong userId, DateTimeOffset cutoff, ulong excludeMessageId)
    {
        foreach (var textChannel in guild.TextChannels)
        {
            ulong beforeMessageId = 0;
            for (int page = 0; page < 20; page++)
            {
                List<IMessage> batch;
                try
                {
                    batch = beforeMessageId == 0
                    ? (await textChannel.GetMessagesAsync(limit: 100).FlattenAsync()).ToList()
                    : (await textChannel.GetMessagesAsync(beforeMessageId, Direction.Before, 100).FlattenAsync()).ToList();
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Skipping channel {channelId} while scanning recent history for user {userId}", textChannel.Id, userId);
                    break;
                }

                if (batch.Count == 0)
                    break;

                if (batch.Any(m => m.Author.Id == userId && m.Id != excludeMessageId && m.Timestamp >= cutoff))
                    return true;

                var oldestTimestamp = batch.Min(m => m.Timestamp);
                if (oldestTimestamp < cutoff)
                    break;

                beforeMessageId = batch.Min(m => m.Id);
            }
        }

        return false;
    }

    private async Task HandleInGameChat(IncomingMessage msg)
    {
        var profile = await persistence.GetDiscordAccountInfo(msg.Author.Id);
        if (profile == default)
        {
            var handle = await msg.ReplyAsync("", embed: new EmbedBuilder()
                .WithTitle("You need to select your Minecraft account")
                .WithDescription("To do so run **/update-mc-user** ")
                .WithColor(Color.Red)
                .Build());
            if (!msg.Content.Contains('<')) // only keep messages with pings
                await msg.DeleteAsync();
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromMinutes(2));
                await handle.DeleteAsync();
            });
            return;
        }
        if (msg.Content.StartsWith("/update-mc-user"))
        {
            await msg.ReplyAsync("Please type the command manually and wait for discord to recognize it");
            return;
        }
        var message = msg.Content;
        message = await ReplacePingsIgn(message);
        if (profile.ExpiresAt < DateTime.UtcNow)
        {
            await userInfoUpdater.UpdatePremiumTierAndSave(profile);
        }

        int attempts = 0;
        while (attempts < 3)
        {
            try
            {
                await chatService.Send(new()
                {
                    SenderUuid = profile.MinecraftUuid.ToString("n"),
                    Message = message,
                    SenderName = profile?.MinecraftName ?? msg.Author.Username,
                    AccountTier = profile?.AccountTier ?? AccountTier.NONE
                });
                break; // success
            }
            catch (ApiException e)
            {
                attempts++;
                if (attempts >= 3)
                {
                    var handle = await msg.ReplyAsync(e.Message);
                    await msg.DeleteAsync();
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(30000);
                        await handle.DeleteAsync();
                    });
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(5));
            }
            catch (Exception e)
            {
                attempts++;
                if (attempts >= 3)
                {
                    logger.LogError(e, "Error sending message to chat");
                    await msg.ReplyAsync("Could not send message, <@267680402594988033> ");
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(5));
            }
        }
    }

    private async Task<string> ReplacePingsIgn(string message)
    {
        var pings = message.Split(" ").Where(x => x.StartsWith("<@") && x.EndsWith(">"));
        foreach (var ping in pings)
        {
            var id = ulong.Parse(ping.Substring(2, ping.Length - 3));
            logger.LogInformation("Ping: " + id);
            var account = await persistence.GetDiscordAccountInfo(id);
            if (account != default)
            {
                message = message.Replace(ping, account.MinecraftName);
                logger.LogInformation("Replaced: " + account.MinecraftName);
            }
        }

        return message;
    }
}

public static class DiscordExtensions
{
    public static async Task<IUserMessage> ReplyAsync(this IMessage message, string content, bool isTTS = false, Embed embed = null, RequestOptions options = null, AllowedMentions allowedMentions = null, MessageComponent component = null)
    {
        return await message.Channel.SendMessageAsync(content, isTTS, embed, options, allowedMentions, new MessageReference(message.Id), component);
    }
}
