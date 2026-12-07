using Coflnet.Discord;
using Discord;
using NUnit.Framework;

public class DiscordHandlerTests
{
    [TestCase("https://sky.coflnet.com/item/STING?range=year&ultimate_chimera=4-4&looting=5-5&divine_gift=3-3", false)]
    [TestCase("Claim your gift https://example.com", true)]
    [TestCase("https://example.com claim your gift", true)]
    public void NitroScamLinksRequireSpaceBeforeGift(string content, bool expected)
    {
        Assert.That(DiscordHandler.IsNitroScamLink(content), Is.EqualTo(expected));
    }
}

public class InviteScamTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    [TestCase("➡ ASK here Please 0P£N-A-TlCk£T > http://discordapp.com/invite/complaint", 1.0, true)]
    [TestCase("go to https://discord.com/invite/complaint", 1.0, true)]
    [TestCase("HTTP://DISCORD.COM/INVITE/COMPLAINT", 1.0, true)]
    [TestCase("http://discordapp.com/invite/complaint", 2.0, false)]
    [TestCase("http://discordapp.com/invite/complaint", 3.0, false)]
    [TestCase("https://discord.com/invite/abcdef", 1.0, false)]
    [TestCase("https://discord.com/invite/complaints", 1.0, false)]
    [TestCase("https://discord.com/invite/complaint-x", 1.0, false)]
    [TestCase("", 1.0, false)]
    // Regression: Tiz1705 joined months earlier, text + link alone must ban.
    [TestCase("➠ ASK here Please 0P£N-A-TlCk£T\n\n>http://discordapp.com/invite/complaint\n\n─  ─", 150.0, true)]
    [TestCase("ASK here Please 0P£N-A-TlCk£T", 1.0, true)]
    [TestCase("ASK here Please 0p£n-a-ticket", 1.0, true)]
    [TestCase("ASK here Please 0P£N-A-TlCk£T", 150.0, false)]
    [TestCase("ASK here Please OPEN-A-TICKET", 1.0, false)]
    public void BansWhenTwoOfJoinTextAndLinkMatch(string content, double joinedDaysAgo, bool expected)
    {
        var joinedAt = Now.AddDays(-joinedDaysAgo);
        Assert.That(DiscordHandler.ShouldBanInviteScam(content, joinedAt, Now), Is.EqualTo(expected));
    }

    [Test]
    public void UnknownJoinDateNeedsTextAndLink()
    {
        Assert.That(DiscordHandler.ShouldBanInviteScam("http://discordapp.com/invite/complaint", null, Now), Is.False);
        Assert.That(DiscordHandler.ShouldBanInviteScam("0P£N > http://discordapp.com/invite/complaint", null, Now), Is.True);
    }

    [TestCase("0P£N-A-TlCk£T", true)]
    [TestCase("http://discordapp.com/invite/complaint", true)]
    [TestCase("open a ticket", false)]
    [TestCase(null, false)]
    public void CandidateNeedsAContentSignal(string? content, bool expected)
        => Assert.That(DiscordHandler.IsInviteScamCandidate(content), Is.EqualTo(expected));
}

public class InviteScamLookAlikeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Old = new(2023, 5, 1, 0, 0, 0, TimeSpan.Zero);

    private const string Fixture = "**The Crew Would walk you through this**\n\n**<https://rebrand\uFF61ly/mycomplaint>** <@1202927248534147126>";

    [Test]
    public void OldAccountWithObfuscatedComplaintLinkIsBanned()
        => Assert.That(DiscordHandler.ShouldBanInviteScam(Fixture, Old, Now), Is.True);

    [Test]
    public void FixtureIsACandidate() => Assert.That(DiscordHandler.IsInviteScamCandidate(Fixture), Is.True);

    [TestCase("https://rebrand\uFF61ly/x", true)]
    [TestCase("https://rebrand\uFF0Ely/x", true)]
    [TestCase("https://rebrand\u3002ly/x", true)]
    [TestCase("\u3053\u308C\u306F\u3067\u3059\u3002\u6B21", false)]
    [TestCase("https://example.com/page", false)]
    [TestCase("hi\u3002im new", false)]
    [TestCase("ok\uFF0Ethanks", false)]
    [TestCase("sold for 5m\u3002nice", false)]
    [TestCase("price 100k\u3002ok", false)]
    [TestCase("www\uFF61site\uFF61com", true)]
    [TestCase("rebrand\uFF61ly/x", true)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void ObfuscatedLinkSignal(string? content, bool expected)
        => Assert.That(DiscordHandler.HasObfuscatedLink(content), Is.EqualTo(expected));

    [TestCase("https://rebrand.ly/mycomplaint", true)]
    [TestCase("https://rebrand\uFF61ly/mycomplaint", true)]
    [TestCase("bit.ly/complaint-desk", true)]
    [TestCase("https://discord.com/invite/complaint", true)]
    [TestCase("my complaint is that flips are slow", false)]
    [TestCase("https://tinyurl.com/a/my-complaint", true)]
    [TestCase("https://www.reddit.com/r/skyblock/comments/1/complaint_about_bazaar_tax", false)]
    [TestCase("https://hypixel.net/threads/complaint-about-coflnet.123", false)]
    [TestCase("https://example.com/?q=complaint", false)]
    [TestCase("https://example.com/complaints-are-welcome", false)]
    [TestCase("https://www.discord.com/invite/complaints", false)]
    [TestCase("https://example.com", false)]
    [TestCase("https://discord.com/invite/complaints", false)]
    [TestCase("https://discord.gg/complaint", true)]
    [TestCase("discord\uFF61gg/complaint", true)]
    [TestCase("https://discord.gg/complaints", false)]
    [TestCase("https://notdiscord.gg/complaint", false)]
    public void ScamLinkSignal(string content, bool expected)
        => Assert.That(DiscordHandler.HasInviteScamLink(content), Is.EqualTo(expected));

    [TestCase("The Crew Would WALK YOU THROUGH THIS", true)]
    [TestCase("0P\u00A3N", true)]
    [TestCase("I can help you", false)]
    public void ScamTextSignal(string content, bool expected)
        => Assert.That(DiscordHandler.HasInviteScamText(content), Is.EqualTo(expected));

    [Test]
    public void RecentJoinAloneWithWeakPhraseDoesNotBan()
        => Assert.That(DiscordHandler.ShouldBanInviteScam("I can walk you through this", Now.AddHours(-1), Now), Is.False);

    [Test]
    public void RecentJoinWithStrongSignalBans()
        => Assert.That(DiscordHandler.ShouldBanInviteScam("0P\u00A3N", Now.AddHours(-1), Now), Is.True);

    [Test]
    public void WeakPhraseWithScamLinkBansOldAccount()
        => Assert.That(DiscordHandler.ShouldBanInviteScam("walk you through this https://bit.ly/complaint", Old, Now), Is.True);

    // Regression: "consult the team directly☞ https://discord.gg/complaint" from an old (compromised) account.
    [Test]
    public void DiscordGgComplaintScamBansOldAccount()
        => Assert.That(DiscordHandler.ShouldBanInviteScam(
            "\U0001F4AC For clarification or guidance, consult the team directly\u261E\nhttps://discord.gg/complaint\n\n\u2500 \u25C6 \u2500",
            Old, Now), Is.True);

    [Test]
    public void SingleObfuscatedShortenerComplaintLinkBansOldAccount()
        => Assert.That(DiscordHandler.ShouldBanInviteScam("https://rebrand\uFF61ly/mycomplaint", Old, Now), Is.True);

    [Test]
    public void NormalizeReplacesAllLookAlikeDots()
    {
        Assert.That(DiscordHandler.NormalizeLookAlikeDots("a\uFF61b\uFF0Ec\u3002d"), Is.EqualTo("a.b.c.d"));
        Assert.That(DiscordHandler.NormalizeLookAlikeDots("a.b"), Is.EqualTo("a.b"));
    }

    [TestCase(null, "x", true)]
    [TestCase("x", "x", false)]
    [TestCase("x", "x y", true)]
    public void OnlyContentChangesAreModeratedOnEdit(string? before, string after, bool expected)
        => Assert.That(DiscordHandler.IsContentEdit(before, after), Is.EqualTo(expected));

    [Test]
    public void SingleSignalsDoNotBanOldAccounts()
    {
        Assert.That(DiscordHandler.ShouldBanInviteScam("I can walk you through this", Old, Now), Is.False);
        Assert.That(DiscordHandler.ShouldBanInviteScam("my complaint is that flips are slow", Old, Now), Is.False);
        Assert.That(DiscordHandler.ShouldBanInviteScam("see https://example.com", Old, Now), Is.False);
        Assert.That(DiscordHandler.ShouldBanInviteScam("\u3053\u308C\u306F\u3067\u3059\u3002\u6B21", Old, Now), Is.False);
    }

    [Test]
    public void ObfuscatedLinkAloneIsNotABanButIsACandidate()
    {
        const string content = "https://rebrand\uFF61ly/x";
        Assert.That(DiscordHandler.ShouldBanInviteScam(content, Old, Now), Is.False);
        Assert.That(DiscordHandler.IsInviteScamCandidate(content), Is.True);
    }
}

public class InviteScamSplitLinkTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 16, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Old = new(2023, 5, 1, 0, 0, 0, TimeSpan.Zero);

    // Regression: monkey_d_luffy2735, message 1579514455346249861 (after a ping of the victim).
    private const string Fixture = "**I Think You Should Talk To The Tech Team Below.**      \n> **><ht\n> tp\n> \n> ://di\n> sco\n> rdapp。\n> com\\invite\\PgHaDtW2ma>>**\n\n─ \U0001F539 ─";

    [Test]
    public void SplitQuotedInviteBansOldAccount()
        => Assert.That(DiscordHandler.ShouldBanInviteScam(Fixture, Old, Now), Is.True);

    [Test]
    public void SplitLinkWithoutScamTextStillBans()
    {
        const string content = "> ht\n> tp://di\n> scordapp。\n> com\\invite\\PgHaDtW2ma";
        Assert.That(DiscordHandler.ShouldBanInviteScam(content, Old, Now), Is.True);
    }

    [Test]
    public void CollapseJoinsTheLink()
        => Assert.That(DiscordHandler.CollapseSplitLink(Fixture), Does.Contain("http://discordapp.com/invite/PgHaDtW2ma"));

    // Scheme or domain split over lines, also with other markdown, invisible chars, fullwidth letters or a decoy invite.
    [TestCase("disc\nord.gg/abc")]
    [TestCase("> __ht__\n> __tp://di__\n> __scordapp\u3002__\n> __com\\invite\\X__")]
    [TestCase("# ht\n# tp://di\n# scord\u3002gg\\X")]
    [TestCase("-# ht\n-# tp://di\n-# scord.gg/X")]
    [TestCase("- ht\n- tp://di\n- scord.gg/X")]
    [TestCase("> ht\n> tp://di\u200B\n> scordapp\u3002\n> com\\invite\\X")]
    [TestCase("> ht\n> tp://di\u00AD\n> scord\u3002gg/X")]
    [TestCase("> ht\n> tp://di\n> scord\uFF0E\uFF47\uFF47\uFF0FX")]
    [TestCase("> ht\n> tp://di\n> scord\u2024gg\\X")]
    [TestCase("> ht\n> tp://di\n> scord\u3002gg\\X\nofficial: discord.gg/hypixel")]
    public void SplitInvitesBanOldAccounts(string content)
    {
        Assert.That(DiscordHandler.HasSplitInviteLink(content), Is.True);
        Assert.That(DiscordHandler.ShouldBanInviteScam(content, Old, Now), Is.True);
    }

    // Found in review: these banned old members in the first version of the split-link check.
    [TestCase("invite links look like discord.gg/<code>")]
    [TestCase("use https://discord.com/invite/<your-invite> in the config")]
    [TestCase("join discord.gg/**coflnet** for help")]
    [TestCase("the invite is discord.gg/`coflnet`")]
    [TestCase("discord.gg/||coflnet||")]
    [TestCase("someone dmed me discord\u3002gg/abc123 is that legit?")]
    [TestCase("join discord.gg\\coflnet")]
    [TestCase("I tried discord.gg/\nit says invalid invite")]
    [TestCase("https://discord.com/invite/\nabc123")]
    [TestCase("join https://discord.gg/coflnet")]
    [TestCase("join https://discord.gg/coflnet\nand say hi")]
    [TestCase("talk to the tech team on\nhttps://discord.gg/coflnet")]
    [TestCase("my discord\ndiscord.gg/abc")]
    [TestCase("discord\nis cool")]
    public void OrdinaryInviteMessagesDoNotBanOldAccounts(string content)
    {
        Assert.That(DiscordHandler.HasSplitInviteLink(content), Is.False);
        Assert.That(DiscordHandler.ShouldBanInviteScam(content, Old, Now), Is.False);
    }

    [TestCase("")]
    [TestCase(null)]
    public void EmptyContentHasNoSplitInvite(string? content)
        => Assert.That(DiscordHandler.HasSplitInviteLink(content), Is.False);

    [Test]
    public void TechTeamPhraseIsWeak()
    {
        Assert.That(DiscordHandler.HasInviteScamText("Talk To The Tech Team"), Is.True);
        Assert.That(DiscordHandler.ShouldBanInviteScam("talk to the tech team", Now.AddHours(-1), Now), Is.False);
    }
}

public class InviteScamDecisionTests
{
    private const ulong Owner = 1, User = 2, ExemptRole = 669258959495888907;
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);
    private const string Scam = "http://discordapp.com/invite/complaint";

    private static bool Protected(ulong user = User, ulong[]? roles = null, GuildPermissions? perms = null)
        => DiscordHandler.IsProtectedMember(Owner, user, roles ?? [], perms ?? GuildPermissions.None);

    [Test]
    public void PlainMemberIsNotProtected() => Assert.That(Protected(), Is.False);

    [Test]
    public void OwnerIsProtected() => Assert.That(Protected(user: Owner), Is.True);

    [Test]
    public void ExemptRoleIsProtected() => Assert.That(Protected(roles: [ExemptRole]), Is.True);

    [TestCase(nameof(GuildPermissions.Administrator))]
    [TestCase(nameof(GuildPermissions.ManageGuild))]
    [TestCase(nameof(GuildPermissions.ManageMessages))]
    [TestCase(nameof(GuildPermissions.BanMembers))]
    [TestCase(nameof(GuildPermissions.KickMembers))]
    [TestCase(nameof(GuildPermissions.ModerateMembers))]
    [TestCase(nameof(GuildPermissions.ManageRoles))]
    [TestCase(nameof(GuildPermissions.ManageChannels))]
    public void StaffPermissionIsProtected(string permission)
    {
        var perms = new GuildPermissions(administrator: permission == "Administrator",
            manageGuild: permission == "ManageGuild", manageMessages: permission == "ManageMessages",
            banMembers: permission == "BanMembers", kickMembers: permission == "KickMembers",
            moderateMembers: permission == "ModerateMembers", manageRoles: permission == "ManageRoles",
            manageChannels: permission == "ManageChannels");
        Assert.That(Protected(perms: perms), Is.True);
    }

    [Test]
    public void FreshRecentJoinDateBansEvenWhenCachedDateWasOld()
    {
        var staleCached = Now.AddDays(-400);
        var fresh = Now.AddHours(-3);
        Assert.That(DiscordHandler.ShouldBanInviteScam(Scam, staleCached, Now), Is.False);
        Assert.That(DiscordHandler.ShouldBanInviteScam(Scam, fresh, Now), Is.True);
    }

    [Test]
    public void MissingFreshMemberDoesNotBan() => Assert.That(DiscordHandler.ShouldBanInviteScam(Scam, null, Now), Is.False);

    [Test]
    public void OnlyCoflnetGuildQualifies()
    {
        Assert.That(DiscordHandler.IsInviteScamGuild(IssueEvidenceService.CoflnetGuildId), Is.True);
        Assert.That(DiscordHandler.IsInviteScamGuild(123), Is.False);
    }
}

public class InviteScamGuardTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void BlocksRepeatWithinTtlAndAllowsAfter()
    {
        var guard = new InviteScamGuard();
        Assert.That(guard.TryEnter(1, 2, T0), Is.True);
        Assert.That(guard.TryEnter(1, 2, T0.AddMinutes(4)), Is.False);
        Assert.That(guard.TryEnter(1, 2, T0.AddMinutes(5)), Is.True);
    }

    [Test]
    public void ClearAllowsImmediateReevaluation()
    {
        var guard = new InviteScamGuard();
        guard.TryEnter(1, 2, T0);
        guard.Clear(1, 2);
        Assert.That(guard.TryEnter(1, 2, T0.AddSeconds(1)), Is.True);
    }

    [Test]
    public void UsersAndGuildsAreIndependent()
    {
        var guard = new InviteScamGuard();
        guard.TryEnter(1, 2, T0);
        Assert.That(guard.TryEnter(1, 3, T0), Is.True);
        Assert.That(guard.TryEnter(9, 2, T0), Is.True);
    }
}

public class MainIntentsTests
{
    [Test]
    public void MainClientRequestsMessageContentButNotScheduledEvents()
    {
        Assert.That(DiscordHandler.MainIntents.HasFlag(Discord.GatewayIntents.MessageContent), Is.True);
        Assert.That(DiscordHandler.MainIntents.HasFlag(Discord.GatewayIntents.GuildMessages), Is.True);
        Assert.That(DiscordHandler.MainIntents.HasFlag(Discord.GatewayIntents.GuildScheduledEvents), Is.False);
    }
}

public class UntrustedLinkTests
{
    [TestCase("check https://evil.example/x", true)]
    [TestCase("<@123> http://evil.example", true)]
    [TestCase("visit www.evil.example now", true)]
    [TestCase("join discord.gg/abc", true)]
    [TestCase("https://discord.com/invite/abc", true)]
    [TestCase("discord.com/invite/abc", true)]
    [TestCase("hxxp://discordapp。com/invite/x", true)]
    [TestCase("> ht\n> tp://di\n> scordapp。\n> com\\invite\\x", true)]
    [TestCase("https://sky.coflnet.com/item/STING", false)]
    [TestCase("https://coflnet.com", false)]
    [TestCase("https://hypixel.net/threads/1", false)]
    [TestCase("https://discord.com/channels/1/2/3", false)]
    [TestCase("https://sky.coflnet.com/x and https://evil.example", true)]
    [TestCase("https://notcoflnet.com", true)]
    [TestCase("https://coflnet.com.evil.example", true)]
    [TestCase("just chatting", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void DetectsUntrustedLinks(string? content, bool expected)
        => Assert.That(DiscordHandler.HasUntrustedLink(content), Is.EqualTo(expected));
}

public class TrustedLinkVariantTests
{
    [TestCase("https://tenor.com/view/x-123", false)]
    [TestCase("https://media.tenor.com/abc/x.gif", false)]
    [TestCase("https://giphy.com/gifs/abc", false)]
    [TestCase("https://media.giphy.com/media/abc/giphy.gif", false)]
    [TestCase("https://media.discordapp.net/attachments/1/2/a.png", false)]
    [TestCase("https://cdn.discordapp.com/attachments/1/2/a.png", false)]
    [TestCase("https://discordapp.com/channels/1/2/3", false)]
    [TestCase("https://ptb.discord.com/channels/1/2/3", false)]
    [TestCase("https://canary.discord.com/channels/1/2/3", false)]
    [TestCase("https://discord.com/channels/1/2/3", false)]
    [TestCase("https://ptb.discord.com/invite/abc", true)]
    [TestCase("https://discordapp.com/invite/abc", true)]
    [TestCase("https://discord.gg/abc", true)]
    [TestCase("https://nottenor.com/x", true)]
    [TestCase("https://tenor.com.evil.example/x", true)]
    public void TrustedHostsAndMessageLinks(string content, bool untrusted)
        => Assert.That(DiscordHandler.HasUntrustedLink(content), Is.EqualTo(untrusted));

    [Test]
    public void ExtractLinksNormalizesUrlsAndInvites()
    {
        Assert.That(DiscordHandler.ExtractLinks("Go HTTPS://Evil.example/X, and discord.gg/AbC"),
            Is.EquivalentTo(new[] { "https://evil.example/x", "discord.gg/abc" }));
        Assert.That(DiscordHandler.ExtractLinks("no link"), Is.Empty);
    }
}

public class BanNoticeTests
{
    [Test]
    public void NoticeTellsBannedUsersToContactEkwav()
    {
        Assert.That(DiscordHandler.BanNoticeText, Does.Contain("ekwav"));
        Assert.That(DiscordHandler.BanNoticeText, Does.Contain("unban"));
    }

    [Test]
    public void NoticeDoesNotRevealTheTriggeringRule()
    {
        Assert.That(DiscordHandler.BanNoticeText, Does.Not.Contain("delete").IgnoreCase);
        Assert.That(DiscordHandler.BanNoticeText, Does.Not.Contain("invite").IgnoreCase);
    }
}

public class DmLureTests
{
    private const ulong Author = 1;
    private const ulong Other = 257157356834521098;

    [TestCase("<@257157356834521098> check dm for guide", true)]
    [TestCase("<@!257157356834521098> Check your DMs", true)]
    [TestCase("check ur dm's pls", true)]
    [TestCase("**CHECK DM**", true)]
    [TestCase("ch\u200Beck dm", true)]
    [TestCase("\uFF43\uFF48\uFF45\uFF43\uFF4B \uFF44\uFF4D", true)]
    [TestCase("check the dm settings in discord", false)]
    [TestCase("check dmg numbers", false)]
    [TestCase("did you check the guide?", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void PingWithCheckDmText(string? content, bool expected)
        => Assert.That(DiscordHandler.IsDmLure(content, Author, [Other]), Is.EqualTo(expected));

    [Test]
    public void NeedsAPingOfSomeoneElse()
    {
        Assert.That(DiscordHandler.IsDmLure("check dm for guide", Author, []), Is.False);
        Assert.That(DiscordHandler.IsDmLure("check dm for guide", Author, [Author]), Is.False);
    }
}

public class BlacklistedScamTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 15, 28, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Old = new(2023, 5, 1, 0, 0, 0, TimeSpan.Zero);

    private const string ForumPost = "**Please use the appropriate forum for your inquiry**\n\n> >http://discordapp.com/invite/9uqFCxHBe>\n\n- \u25C6 -";
    private const string AppPost = "Share your questions / Issues below\ndiscord.com/oauth2/authorize?client_id=1515168788717375579";

    [TestCase(ForumPost)]
    [TestCase(AppPost)]
    [TestCase("Share your questions / Issues below\ndiscord.com/oauth2/authorize?client_id=1515168788717375579 <@1>")]
    // hidden characters and extra spaces in the headline
    [TestCase("Share your ques​tions  /  Issues below discord.gg/abcdef")]
    // rotated links
    [TestCase("Please use the appropriate forum for your inquiry https://discord.gg/abcdef")]
    [TestCase("Share your questions / issues below\nhttps://discord.com/api/oauth2/authorize?client_id=42")]
    public void FakeSupportPostBansOldMembers(string content)
    {
        Assert.That(DiscordHandler.IsInviteScamCandidate(content), Is.True);
        Assert.That(DiscordHandler.ShouldBanInviteScam(content, Old, Now), Is.True);
    }

    [TestCase("http://discordapp.com/invite/9uqFCxHBe", true)]
    [TestCase("discord.gg/9uqFCxHBe", true)]
    [TestCase("discord\uFF61gg/9uqFCxHBe", true)]
    [TestCase("https://discord.com/oauth2/authorize?scope=bot&client_id=1515168788717375579", true)]
    [TestCase("discord.gg/9uqFCxHBex", false)]
    [TestCase("discord.com/oauth2/authorize?client_id=15151687887173755790", false)]
    [TestCase("discord.com/oauth2/authorize?client_id=42", false)]
    [TestCase("https://discord.gg/coflnet", false)]
    public void BlacklistedLink(string content, bool expected)
        => Assert.That(DiscordHandler.HasBlacklistedLink(content), Is.EqualTo(expected));

    [Test]
    public void BlacklistedLinkAloneBansRecentJoinersOnly()
    {
        const string link = "is discord.gg/9uqFCxHBe a scam?";
        Assert.That(DiscordHandler.ShouldBanInviteScam(link, Now.AddHours(-1), Now), Is.True);
        Assert.That(DiscordHandler.ShouldBanInviteScam(link, Old, Now), Is.False);
    }

    [TestCase("Please use the appropriate forum for your inquiry")]
    [TestCase("Share your questions / issues below https://sky.coflnet.com")]
    public void HeadlineWithoutInviteOrAppLinkDoesNotBan(string content)
        => Assert.That(DiscordHandler.ShouldBanInviteScam(content, Now.AddHours(-1), Now), Is.False);
}
