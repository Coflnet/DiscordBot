

// Add services to the container.
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
using Coflnet.Discord;
using Coflnet.Sky.Api.Client.Api;
using Coflnet.Sky.McConnect.Api;
using Coflnet.Sky.ModCommands.Client.Api;
using Coflnet.Sky.PlayerName.Client.Api;
using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Octokit.GraphQL;
using Coflnet.DiscordBot.Telemetry;
using RestSharp;

public class Commands : InteractionModuleBase
{
    ISearchApi searchApi;
    ILogger<Commands> logger;
    ProfileClient profileClient;
    Persistence persistence;
    UserInfoUpdater userInfoUpdater;
    ChatService chatService;
    Coflnet.Payments.Client.Api.ITransactionApi transactionApi;
    IConnectApi connectApi;
    Coflnet.Payments.Client.Api.IUserApi userApi;
    Coflnet.Payments.Client.Api.ITopUpApi topUpApi;
    Coflnet.Payments.Client.Api.ITierSlotsApi tierSlotsApi;
    IPlayerNameApi playerNameApi;
    IVpsApi vpsApi;
    IConfiguration configuration;
    public Commands(ISearchApi searchApi,
                    ILogger<Commands> logger,
                    ProfileClient profileClient,
                    Persistence persistence,
                    Coflnet.Payments.Client.Api.ITransactionApi transactionApi,
                    IConnectApi connectApi,
                    UserInfoUpdater userInfoUpdater,
                    ChatService chatService,
                    Coflnet.Payments.Client.Api.IUserApi userApi,
                    Coflnet.Payments.Client.Api.ITopUpApi topUpApi,
                    IConfiguration configuration,
                    IVpsApi vpsApi,
                    Coflnet.Payments.Client.Api.ITierSlotsApi tierSlotsApi,
                    IPlayerNameApi playerNameApi)
    {
        this.searchApi = searchApi;
        this.logger = logger;
        this.profileClient = profileClient;
        this.persistence = persistence;
        this.userInfoUpdater = userInfoUpdater;
        this.chatService = chatService;
        this.transactionApi = transactionApi;
        this.connectApi = connectApi;
        this.userApi = userApi;
        this.topUpApi = topUpApi;
        this.configuration = configuration;
        this.vpsApi = vpsApi;
        this.tierSlotsApi = tierSlotsApi;
        this.playerNameApi = playerNameApi;
    }

    public override Task BeforeExecuteAsync(ICommandInfo command)
    {
        Console.WriteLine("BeforeExecuteAsync " + command.Name);
        return base.BeforeExecuteAsync(command);
    }

    public override Task AfterExecuteAsync(ICommandInfo command)
    {
        return base.AfterExecuteAsync(command);
    }

    [SlashCommand("update-mc-user", "Request an update to Minecraft user via hypixel profile", true)]
    public async Task UpdateMcUser([Summary("name", "Minecraft user name"), Autocomplete(typeof(McNameAutocompleteHandler))] string userName)
    {
        await DeferAsync(ephemeral: true);
        try
        {
            await LinkMcUser(userName);
        }
        catch (MinecraftAccountNotVerifiedException e)
        {
            await ShowError(
                $"""
                The Minecraft account `{e.MinecraftName}` isn't verified with Coflnet yet.
                To verify it:

                1. Install and launch the SkyCofl mod
                2. Join Hypixel
                3. Run `/cofl verify` in the in-game chat and follow the steps
                4. Rerun `/update-mc-user`
                """);
        }
        catch (ProfileLookupException e)
        {
            logger.LogError(e, "Hypixel profile lookup failed for {name}", userName);
            await ShowError("Couldn't reach the Hypixel profile service, please try again in a few minutes");
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failed to link minecraft user {name} for {discordId}", userName, Context.Interaction.User.Id);
            await ShowError("Something went wrong while linking, please try again later");
        }
    }

    private sealed class ProfileLookupException(Exception inner) : Exception("Profile lookup failed", inner);

    private async Task<ProfileClient.HypixelProfile> LookupProfile(string uuid, bool forceRefresh = false)
    {
        try
        {
            return await profileClient.GetLookup(uuid, forceRefresh);
        }
        catch (Exception e)
        {
            throw new ProfileLookupException(e);
        }
    }

    private Task ShowError(string description)
    {
        return ModifyOriginalResponseAsync(msg =>
        {
            msg.Embed = new EmbedBuilder()
                .WithTitle("Error")
                .WithDescription(description)
                .WithColor(Color.Red)
                .Build();
        });
    }

    private async Task LinkMcUser(string userName)
    {
        var user = (await searchApi.ApiSearchPlayerPlayerNameGetAsync(userName)).FirstOrDefault();
        if (user == null)
        {
            await ShowError($"No Minecraft player named `{userName}` found");
            return;
        }
        await FollowupAsync("", embed: new EmbedBuilder()
            .WithTitle("Checking ownership")
            .WithDescription($"Updating Minecraft user `{user.Name}` with UUID `{user.Uuid}`")
            .WithColor(Color.Blue)
            .Build(), ephemeral: true);
        var profile = await LookupProfile(user.Uuid);

        if (DoesNotMatchExecutor(profile))
        {
            profile = await LookupProfile(user.Uuid, true);
        }
        if (DoesNotMatchExecutor(profile))
        {
            logger.LogInformation("Profile data: " + Newtonsoft.Json.JsonConvert.SerializeObject(profile));
            await ModifyOriginalResponseAsync(msg =>
            {
                msg.Embed = new EmbedBuilder()
                    .WithTitle("Error")
                    .WithDescription(
                    $"""
                    The player `{user.Name}` has not linked their Discord account to their Hypixel account.
                    Join Hypixel and follow these steps to set your Discord link:

                    1. Click on My Profile (Right Click) in a Hypixel lobby
                    2. Click on `Social Media` (Player head next to compas)
                    3. Left-click on `Discord`
                    4. Paste this in the Minecraft ingame chat: {Context.Interaction.User.Username}
                    5. Rerun this command
                    """)
                    .WithColor(Color.Red)
                    .Build();
            });
            return;
        }

        var existing = await persistence.GetDiscordAccountInfo(Context.Interaction.User.Id) ?? new DiscordAccountInfo();
        if (Context.Client is DiscordSocketClient socketClient)
        {
            userInfoUpdater.SetDiscordClient(socketClient);
        }
        else
        {
            logger.LogWarning("Client is not a DiscordSocketClient, cannot set discord client");
        }
        await userInfoUpdater.UpdateuserDetails(Context.Interaction.User.Id, user, existing);
        await ModifyOriginalResponseAsync(msg =>
        {
            msg.Embed = new EmbedBuilder()
                .WithTitle("Success")
                .WithDescription($"Your Minecraft account `{user.Name}` has been linked to your Discord account")
                .WithColor(Color.Green)
                .Build();
        });
    }

    [SlashCommand("run", "Run a command as one of your minecraft accounts", true)]
    public async Task RunCommand([Summary("command", "The command to run")] string command, [Summary("player", "Command to run"), Autocomplete,] string? playerName = null)
    {
        await DeferAsync(ephemeral: true);
        var profile = await persistence.GetDiscordAccountInfo(Context.Interaction.User.Id);
        if (profile == null)
        {
            await FollowupAsync("You have no linked any Minecraft accounts, please run `/update-mc-user` first");
            return;
        }
        if (playerName == null)
        {
            playerName = profile?.MinecraftName;
            if (playerName == null)
            {
                await FollowupAsync("You have no linked any Minecraft accounts, please run `/update-mc-user` first");
                return;
            }
        }
        var user = (await searchApi.ApiSearchPlayerPlayerNameGetAsync(playerName)).First();
        if (user == null)
        {
            await FollowupAsync("No user found with that name");
            return;
        }
        var accountUuid = Guid.Parse(user.Uuid);
        if (!profile!.MinecraftUuids.Contains(accountUuid))
        {
            await FollowupAsync("", embed: new EmbedBuilder()
                .WithTitle("Error")
                .WithDescription(
                $"""
                The player `{user.Name}` is not linked to your Discord account.
                Join Hypixel and follow these steps to set your Discord link:

                1. Click on My Profile (Right Click) in a Hypixel lobby
                2. Click on `Social Media` (Player head next to compas)
                3. Left-click on `Discord`
                4. Paste this in the Minecraft ingame chat: {Context.Interaction.User.Username}
                5. Run `/update-mc-user` command
                """)
                .WithColor(Color.Red)
                .Build());
            return;
        }
        await vpsApi.VpsExecutePostAsync(new(new()
        {
            Command = command,
            MinecraftName = playerName,
            UserId = Context.Interaction.User.Id.ToString(),
        }));
        await FollowupAsync($"Sent comand to be executed as `{playerName}` nothing will happen if there is no connection");
    }


    [SlashCommand("transactions", "List a users transactions", true)]
    [IntegrationType(ApplicationIntegrationType.GuildInstall, ApplicationIntegrationType.UserInstall)]
    [CommandContextType(InteractionContextType.PrivateChannel, InteractionContextType.BotDm, InteractionContextType.Guild)]
    [DefaultMemberPermissions(GuildPermission.ManageRoles)]
    public async Task GetTransactions(string user)
    {
        var roles = (Context.User as SocketGuildUser)?.Roles;
        if (Context.User.Id != 267680402594988033 && !roles.Any(r => r.Id == 869942341442600990 || r.Id == 842102236024930304))
        {
            logger.LogWarning("User {userId} ({id}) tried to get transactions of {user}", Context.User.GlobalName, Context.User.Id, user);
            await RespondAsync("You need to be a moderator to use this command", ephemeral: true);
            return;
        }
        try
        {
            var userId = await FindUserId(user);
            if (userId == null)
            {
                return;
            }
            logger.LogInformation("User {userId} ({id}) requested transactions of {user}", Context.User.GlobalName, Context.User.Id, userId);
            var transactionsTask = transactionApi.TransactionUUserIdGetAsync(userId, 0, 10);
            var slotsTask = GetTierSlots(userId);
            var userInfo = await userApi.UserUserIdGetAsync(userId);
            var transactions = await transactionsTask;
            var slots = await slotsTask;
            await FollowupAsync("", ephemeral: true, embed: new EmbedBuilder()
                .WithTitle("Transactions for " + userId)
                .WithDescription(TransactionsDescription(userInfo, transactions)
                    + "\n\n" + TierSlotsDescription(userId, slots, DateTime.UtcNow))
                .WithColor(Color.Green)
                .Build());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error executing transactions command for {user}", user);
            try { await FollowupAsync("An error occurred while fetching transactions", ephemeral: true); } catch { }
        }
    }

    // Slots are shown next to the transactions so a purchase that went into a slot is
    // visible. Slots assigned to one of the user's Minecraft accounts are the ones the
    // user cannot see on their account page. A failure here must not hide the transactions.
    private async Task<TierSlotOverview> GetTierSlots(string userId)
    {
        try
        {
            var owned = tierSlotsApi.ApiTierSlotsOwnerOwnerIdGetAsync(userId);
            var received = tierSlotsApi.ApiTierSlotsAccessGetAsync(userId);
            var accounts = (await connectApi.ConnectUserUserIdGetAsync(userId))?.Accounts?
                .Select(a => NormalizeMinecraftUuid(a.AccountUuid)).Where(u => u != null)
                .Distinct().Take(MaxLinkedAccounts).ToList() ?? new List<string>();
            var perAccount = await Task.WhenAll(accounts.Select(async uuid =>
                (uuid, slots: await tierSlotsApi.ApiTierSlotsAccessGetAsync(userId, uuid))));
            var ownedSlots = await owned;
            var names = await GetPlayerNames(accounts
                .Concat(ownedSlots.Select(s => NormalizeMinecraftUuid(s.MinecraftUuid)))
                .Where(u => u != null).Distinct().ToList());
            return new TierSlotOverview(ownedSlots, await received,
                perAccount.ToDictionary(a => a.uuid, a => a.slots), names);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not load tier slots for {user}", userId);
            return null;
        }
    }

    private async Task<Dictionary<string, string>> GetPlayerNames(List<string> uuids)
    {
        if (uuids.Count == 0)
            return new Dictionary<string, string>();
        try
        {
            return (await playerNameApi.PlayerNameNamesBatchPostAsync(uuids))?
                .Where(n => !string.IsNullOrEmpty(n.Value))
                .ToDictionary(n => NormalizeMinecraftUuid(n.Key) ?? n.Key, n => n.Value)
                ?? new Dictionary<string, string>();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not resolve player names for tier slots");
            return new Dictionary<string, string>();
        }
    }

    internal record TierSlotOverview(
        IEnumerable<Coflnet.Payments.Client.Model.TierSlotAccess> Owned,
        IEnumerable<Coflnet.Payments.Client.Model.TierSlotAccess> Received,
        IReadOnlyDictionary<string, List<Coflnet.Payments.Client.Model.TierSlotAccess>> ByMinecraftAccount,
        IReadOnlyDictionary<string, string> PlayerNames);

    internal const int MaxListedSlots = 10;
    internal const int MaxLinkedAccounts = 20;

    internal static string TierSlotsDescription(string userId, TierSlotOverview overview, DateTime now)
    {
        if (overview == null)
            return "Premium slots: could not be loaded";
        string Name(string uuid)
        {
            var key = NormalizeMinecraftUuid(uuid);
            return key != null && overview.PlayerNames.TryGetValue(key, out var name)
                ? $"`{name}`" : $"`{uuid}`";
        }
        string From(Coflnet.Payments.Client.Model.TierSlotAccess s)
            => s.OwnerId == userId ? "own slot" : $"from user {s.OwnerId}";
        var lines = new List<string>();

        var onAccounts = overview.ByMinecraftAccount
            .SelectMany(a => a.Value.Where(s => s.Expires > now).Select(s => (uuid: a.Key, slot: s)))
            .OrderBy(a => a.slot.Expires).ToList();
        lines.Add($"Premium on linked Minecraft accounts: **{onAccounts.Count}**"
            + (overview.ByMinecraftAccount.Count == 0 ? " (no linked accounts)" : ""));
        AddCapped(lines, onAccounts.Select(a =>
            $"{Name(a.uuid)}: #{a.slot.Id} {a.slot.Tier} until {FormatSlotTime(a.slot.Expires)}, {From(a.slot)}"
            + (string.IsNullOrEmpty(a.slot.AssignedUserId) ? "" : $" (only for user {a.slot.AssignedUserId})")));

        var active = overview.Owned.Where(s => s.Expires > now).OrderBy(s => s.Expires).ToList();
        var expired = overview.Owned.Count() - active.Count;
        lines.Add($"Premium slots owned: **{active.Count}** active" + (expired > 0 ? $", {expired} expired" : ""));
        AddCapped(lines, active.Select(s => $"#{s.Id} {s.Tier} until {FormatSlotTime(s.Expires)} → {SlotTarget(s, Name)}"));

        var toAccount = overview.Received
            .Where(s => s.OwnerId != userId && s.Expires > now && string.IsNullOrEmpty(s.MinecraftUuid))
            .OrderBy(s => s.Expires).ToList();
        if (toAccount.Count > 0)
        {
            lines.Add($"Assigned to this account by others: **{toAccount.Count}**");
            AddCapped(lines, toAccount.Select(s => $"#{s.Id} {s.Tier} until {FormatSlotTime(s.Expires)} from user {s.OwnerId}"));
        }
        return string.Join("\n", lines);
    }

    private static void AddCapped(List<string> lines, IEnumerable<string> entries)
    {
        var list = entries.ToList();
        lines.AddRange(list.Take(MaxListedSlots));
        if (list.Count > MaxListedSlots)
            lines.Add($"… {list.Count - MaxListedSlots} more");
    }

    private static string SlotTarget(Coflnet.Payments.Client.Model.TierSlotAccess slot, Func<string, string> name)
    {
        var target = new List<string>();
        if (!string.IsNullOrEmpty(slot.MinecraftUuid))
            target.Add("mc " + name(slot.MinecraftUuid));
        if (!string.IsNullOrEmpty(slot.AssignedUserId))
            target.Add($"user {slot.AssignedUserId}");
        return target.Count == 0 ? "unassigned" : string.Join(" + ", target);
    }

    internal static string NormalizeMinecraftUuid(string value)
        => Guid.TryParse(value, out var uuid) && uuid != Guid.Empty ? uuid.ToString("N") : null;

    private static string FormatSlotTime(DateTime time)
        => time.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " UTC";

    internal static string TransactionsDescription(
        Coflnet.Payments.Client.Model.User userInfo,
        IEnumerable<Coflnet.Payments.Client.Model.ExternalTransaction> transactions)
    {
        var balance = FormattableString.Invariant($"Balance: **{userInfo.Balance:N0}** CoflCoins");
        if (userInfo.AvailableBalance != userInfo.Balance)
            balance += FormattableString.Invariant($" (available: **{userInfo.AvailableBalance:N0}**)");
        return balance + "\n\n" + string.Join("\n", transactions.Select(t => $"{t.Id} {t.TimeStamp} {t.Amount} {t.ProductId} - {t.Reference}"));
    }

    [SlashCommand("compensate", "Compensate a user", true)]
    [DefaultMemberPermissions(GuildPermission.Administrator)]
    [RequireRole(842102236024930304)]
    public async Task Compensate(string user, string amount, string reason)
    {
        try
        {
            var userId = await FindUserId(user);
            if (userId == null)
            {
                return;
            }
            if (!int.TryParse(amount, out var parsedAmount))
            {
                await FollowupAsync("Invalid amount");
                return;
            }
            await topUpApi.TopUpCustomPostAsync(userId, new()
            {
                Amount = parsedAmount,
                ProductId = "compensation",
                Reference = reason
            });
            logger.LogInformation("User {userId} ({id}) compensated {user} with {amount} by {executor}", Context.User.GlobalName, Context.User.Id, userId, parsedAmount, Context.User.Id);
            await FollowupAsync("", ephemeral: true, embed: new EmbedBuilder()
                .WithTitle("Compensated " + userId)
                .WithDescription($"Compensated {userId} with {parsedAmount} - {reason}")
                .WithColor(Color.Green)
                .Build());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error executing compensate command for {user}", user);
            try { await FollowupAsync("An error occurred while compensating user", ephemeral: true); } catch { }
        }
    }

    [SlashCommand("delete-bot-messages", "Delete messages from a bot/app in the current channel", true)]
    [DefaultMemberPermissions(GuildPermission.Administrator)]
    [RequireUserPermission(GuildPermission.Administrator)]
    [CommandContextType(InteractionContextType.Guild)]
    public async Task DeleteBotMessages([Summary("bot", "The bot/app user to delete messages from")] IUser bot, [Summary("limit", "Number of messages to check (max 100)")] int limit = 100)
    {
        await DeferAsync(ephemeral: true);

        if (!bot.IsBot)
        {
            await FollowupAsync("The specified user is not a bot", ephemeral: true);
            return;
        }

        if (limit < 1 || limit > 100)
        {
            await FollowupAsync("Limit must be between 1 and 100", ephemeral: true);
            return;
        }

        var channel = Context.Channel as ITextChannel;
        if (channel == null)
        {
            await FollowupAsync("This command can only be used in text channels", ephemeral: true);
            return;
        }

        var messages = await channel.GetMessagesAsync(limit).FlattenAsync();
        var botMessages = messages.Where(m => m.Author.Id == bot.Id && (DateTimeOffset.UtcNow - m.CreatedAt).TotalDays < 14).ToList();

        if (botMessages.Count == 0)
        {
            await FollowupAsync($"No messages from {bot.Username} found in the last {limit} messages", ephemeral: true);
            return;
        }

        await channel.DeleteMessagesAsync(botMessages);

        await FollowupAsync($"Deleted {botMessages.Count} message(s) from {bot.Username}", ephemeral: true);
    }

    [SlashCommand("revert", "Revert a transactions", true)]
    [DefaultMemberPermissions(GuildPermission.Administrator)]
    [RequireRole(842102236024930304)]
    public async Task RevertTransaction(string user, string transactionId)
    {
        try
        {
            var userId = await FindUserId(user);
            if (userId == null)
            {
                logger.LogWarning("Revert aborted, no user resolved for input {user} (transaction {transactionId})", user, transactionId);
                return;
            }
            if (!int.TryParse(transactionId, out var parsedId))
            {
                logger.LogWarning("Revert aborted, invalid transaction id {transactionId} for user {userId}", transactionId, userId);
                await FollowupAsync("Invalid transaction id");
                return;
            }
            logger.LogInformation("Reverting transaction {transactionId} for payments user {userId}", parsedId, userId);
            var transaction = await userApi.UserUserIdTransactionIdDeleteAsync(userId.ToString(), parsedId);
            logger.LogInformation("Reverted transaction {transactionId} for payments user {userId}", parsedId, userId);
            await FollowupAsync("", ephemeral: true, embed: new EmbedBuilder()
                .WithTitle("Reverted " + transactionId)
                .WithDescription($"Reverted transaction {transactionId} for {userId}, changed {transaction.Amount} {transaction.Id} - {transaction.Reference}")
                .WithColor(Color.Green)
                .Build());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error executing revert command for {user}", user);
            System.Diagnostics.Activity.Current.RecordException(ex);
            try { await FollowupAsync("An error occurred while reverting transaction", ephemeral: true); } catch { }
        }
    }

    private async Task<string?> FindUserId(string user)
    {
        try
        {
            await DeferAsync(true);
        }
        catch (Discord.Net.HttpException ex) when (ex.DiscordCode == DiscordErrorCode.InteractionHasAlreadyBeenAcknowledged)
        {
            // Already acknowledged, continue
        }
        if (user.Contains('@'))
        {
            return await GetUserFromEmail(user);
        }
        if (!ulong.TryParse(user.Replace("#", ""), out var userId))
        {
            userId = await GetUserIdFromMcName(user);
            if (userId == 0)
            {
                // GetUserIdFromMcName already told the invoker and logged why
                return null;
            }
        }
        else if (user.Contains("#"))
        {
            return user; // is a license user
        }
        if (userId > 10000000000)
        {
            // discord id, try to get
            var discordInfo = await persistence.GetDiscordAccountInfo(userId);
            if (discordInfo?.MinecraftName == null)
            {
                logger.LogWarning("No verified minecraft account stored for discord id {discordId}", userId);
                await FollowupAsync("No user found with that id (or not verified)");
                return null;
            }
            userId = await GetUserIdFromMcName(discordInfo.MinecraftName);
            if (userId == 0)
            {
                return null;
            }
        }
        return userId.ToString();
    }

    private async Task<string?> GetUserFromEmail(string user)
    {
        var restClient = new RestClient(configuration["INDEXER_BASE_URL"]);
        var request = new RestRequest("/user/" + user, Method.Get);
        var response = await restClient.ExecuteAsync(request);
        if (response.StatusCode != System.Net.HttpStatusCode.OK)
        {
            logger.LogWarning("Indexer user lookup for email returned {statusCode} ({errorMessage})", (int)response.StatusCode, response.ErrorMessage);
            await FollowupAsync("No user found with that email");
            return null;
        }
        var userInfo = Newtonsoft.Json.JsonConvert.DeserializeObject<UserInfo>(response.Content);
        if (userInfo == null)
        {
            logger.LogWarning("Indexer user lookup for email returned an empty body");
            await FollowupAsync("No user found with that email");
            return null;
        }
        return userInfo.Id.ToString();
    }
    public class UserInfo
    {
        public int Id { get; set; }
    }

    /// <summary>Returns the discord/external user id for a minecraft name, 0 when none could be found (invoker is told).</summary>
    private async Task<ulong> GetUserIdFromMcName(string user)
    {
        var uuid = FirstPlayerUuid(await searchApi.ApiSearchPlayerPlayerNameGetAsync(user));
        if (uuid == null)
        {
            logger.LogWarning("Search returned no player for name {playerName}", user);
            await FollowupAsync("No player found with that name");
            return 0;
        }
        var connect = await connectApi.ConnectMinecraftMcUuidGetAsync(uuid);
        if (connect == null || string.IsNullOrEmpty(connect.ExternalId))
        {
            logger.LogWarning("Player {playerName} ({uuid}) has no linked account", user, uuid);
            await FollowupAsync("No user found with that name");
            return 0;
        }
        if (!ulong.TryParse(connect.ExternalId, out var externalId))
        {
            logger.LogWarning("Linked account of {uuid} has a non numeric external id", uuid);
            await FollowupAsync("The linked account of that player has an unexpected id");
            return 0;
        }
        return externalId;
    }

    internal static string? FirstPlayerUuid(IEnumerable<Coflnet.Sky.Api.Client.Model.PlayerResult>? results)
    {
        var uuid = results?.FirstOrDefault()?.Uuid;
        return string.IsNullOrEmpty(uuid) ? null : uuid;
    }

    private bool DoesNotMatchExecutor(ProfileClient.HypixelProfile profile)
    {
        return profile?.SocialMedia?.Links.Where(l => l.Key.ToLower() == "discord").FirstOrDefault().Value != Context.Interaction.User.Username;
    }

    /// <summary>Roles in the Coflnet guild that may mute chat users (the same moderator roles /transactions accepts).</summary>
    internal static readonly ulong[] ChatModeratorRoleIds = { 869942341442600990, 842102236024930304 };

    /// <summary>
    /// Role names are not unique across guilds, so only role ids inside the Coflnet guild grant chat moderation.
    /// </summary>
    internal static bool IsChatModerator(ulong? guildId, IEnumerable<ulong>? roleIds)
        => guildId == IssueEvidenceService.CoflnetGuildId
            && roleIds != null
            && roleIds.Any(ChatModeratorRoleIds.Contains);

    [MessageCommand("Mute for rule 1")]
    [CommandContextType(InteractionContextType.Guild)]
    [RequireUserPermission(ChannelPermission.ManageRoles)]
    public async Task MuteForRule1(IMessage message)
    {
        await ExecuteMute(message, 1);
    }

    private async Task ExecuteMute(IMessage message, int ruleId)
    {
        await DeferAsync();
        var guildUser = Context.User as SocketGuildUser;
        if (!IsChatModerator(Context.Interaction.GuildId, guildUser?.Roles.Select(r => r.Id)))
        {
            logger.LogWarning("User {userId} in guild {guildId} tried to mute for rule {ruleId} without a moderator role",
                Context.User.Id, Context.Interaction.GuildId, ruleId);
            await FollowupAsync("You need to be a moderator to use this command", ephemeral: true);
            return;
        }
        if (message.Author is not SocketWebhookUser user)
        {
            await FollowupAsync("Only chat messages relayed from Minecraft can be muted", ephemeral: true);
            return;
        }
        var displayName = user.Username;
        var apiResult = await searchApi.ApiSearchPlayerPlayerNameGetAsync(displayName);
        var uuid = apiResult.First().Uuid;

        await chatService.Mute(new()
        {
            Muter = Context.User.Id.ToString(),
            Reason = $"rule {ruleId}",
            Uuid = uuid,
            Message = $"Violating rule {ruleId} with message \"{message.Content}\""
        });

        await FollowupAsync($"Muted {displayName} for rule {ruleId}");
    }

    [MessageCommand("Mute for rule 2")]
    [CommandContextType(InteractionContextType.Guild)]
    [RequireUserPermission(ChannelPermission.ManageRoles)]
    public async Task MuteForRule2(IMessage message)
    {
        await ExecuteMute(message, 2);
    }
}
