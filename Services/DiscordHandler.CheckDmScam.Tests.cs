using Discord;
using NUnit.Framework;

public class CheckDmScamTests
{
    private const ulong Author = 1, Other = 2;
    private static readonly ulong[] OtherPing = [Other];

    [TestCase("<@257157356834521098> check dm for guide")]
    [TestCase("check dm")]
    [TestCase("CHECK DMS")]
    [TestCase("please check your dm")]
    [TestCase("check your dms")]
    [TestCase("check ur dm")]
    [TestCase("chk dm")]
    [TestCase("check your direct messages")]
    [TestCase("check direct message")]
    [TestCase("check pm")]
    [TestCase("check pms")]
    [TestCase("check your inbox")]
    [TestCase("look at your dms")]
    [TestCase("see your dm")]
    [TestCase("open your dms")]
    [TestCase("i sent you a dm")]
    [TestCase("send you a DM")]
    [TestCase("i dm'd you")]
    [TestCase("i dmed you")]
    [TestCase("i dmd you")]
    [TestCase("i dm’d you")]
    [TestCase("dming you")]
    [TestCase("check d.m")]
    [TestCase("check d m")]
    [TestCase("check-dm")]
    [TestCase("check:dm")]
    [TestCase("checkdm")]
    [TestCase("chek dm")]
    [TestCase("**check** __dm__")]
    [TestCase("c`heck` ||dm||")]
    [TestCase("hey <@1> please check dm for guide")]
    [TestCase("ch​eck ｄｍ")]
    public void DetectsCheckDmText(string content)
        => Assert.That(DiscordHandler.HasCheckDmText(content), Is.True);

    [TestCase("admin")]
    [TestCase("check admin")]
    [TestCase("dmg")]
    [TestCase("check dmg")]
    [TestCase("check the guide")]
    [TestCase("i'll dm the admin later")]
    [TestCase("check my dm")]
    [TestCase("see my dm")]
    [TestCase("I have to check dms")]
    [TestCase("i'll check my dms later")]
    [TestCase("i will check dms later")]
    [TestCase("open the dm")]
    [TestCase("open dm channel")]
    [TestCase("")]
    [TestCase(null)]
    public void IgnoresOtherText(string? content)
        => Assert.That(DiscordHandler.HasCheckDmText(content), Is.False);

    [Test]
    public void PingNeedsAnotherUser()
    {
        Assert.That(DiscordHandler.PingsOtherUser(Author, OtherPing), Is.True);
        Assert.That(DiscordHandler.PingsOtherUser(Author, [Author]), Is.False);
        Assert.That(DiscordHandler.PingsOtherUser(Author, []), Is.False);
    }

    [Test]
    public void ExactScamMessageFromNewAccountBans()
    {
        const string content = "<@257157356834521098> check dm for guide";
        Assert.That(DiscordHandler.HasCheckDmText(content), Is.True);
        Assert.That(DiscordHandler.ShouldBanCheckDm(content, Author, OtherPing, DiscordHandler.AuthorHistory.None), Is.True);
    }

    [TestCase("check dm", false, DiscordHandler.AuthorHistory.None)]
    [TestCase("i'll dm the admin later", true, DiscordHandler.AuthorHistory.None)]
    [TestCase("check dm", true, DiscordHandler.AuthorHistory.HasOther)]
    [TestCase("check dm", true, DiscordHandler.AuthorHistory.Unknown)]
    public void DoesNotBan(string content, bool pingsOther, DiscordHandler.AuthorHistory history)
        => Assert.That(DiscordHandler.ShouldBanCheckDm(content, Author, pingsOther ? OtherPing : [Author], history), Is.False);

    [TestCase("discord.com/oauth2/authorize?client_id=1515168788717375579  <@257157356834521098>")]
    [TestCase("https://discord.com/oauth2/authorize?client_id=1515168788717375579")]
    [TestCase("https://discord.com/api/oauth2/authorize?client_id=1&scope=bot")]
    [TestCase("https://discord.com/api/v10/oauth2/authorize?client_id=1")]
    [TestCase("https://discordapp.com/oauth2/authorize?client_id=1")]
    [TestCase("https://canary.discord.com/oauth2/authorize?client_id=1")]
    [TestCase("www.discord.com/oauth2/authorize?client_id=1")]
    [TestCase("[claim reward](https://discord.com/oauth2/authorize?client_id=1)")]
    [TestCase("<https://discord.com/oauth2/authorize?client_id=1>")]
    [TestCase("DISCORD.COM/OAUTH2/AUTHORIZE?client_id=1")]
    [TestCase("discord。com/oauth2/authorize?client_id=1")]
    [TestCase("discord.com\\oauth2\\authorize?client_id=1")]
    [TestCase("disc​ord.com/**oauth2**/authorize?client_id=1")]
    public void DetectsDiscordAuthLink(string content)
        => Assert.That(DiscordHandler.HasDiscordAuthLink(content), Is.True);

    [TestCase("discord.com/channels/1/2/3")]
    [TestCase("https://discord.gg/coflnet")]
    [TestCase("notdiscord.com/oauth2/authorize?client_id=1")]
    [TestCase("discord.com/oauth2/token")]
    [TestCase("how do i authorize the bot")]
    [TestCase("")]
    [TestCase(null)]
    public void IgnoresOtherLinks(string? content)
        => Assert.That(DiscordHandler.HasDiscordAuthLink(content), Is.False);

    [Test]
    public void AuthLinkPingFromNewAccountBans()
    {
        const string content = "discord.com/oauth2/authorize?client_id=1515168788717375579  <@257157356834521098>";
        Assert.That(DiscordHandler.ShouldBanCheckDm(content, Author, OtherPing, DiscordHandler.AuthorHistory.None), Is.True);
    }

    [TestCase(false, DiscordHandler.AuthorHistory.None)]
    [TestCase(true, DiscordHandler.AuthorHistory.HasOther)]
    [TestCase(true, DiscordHandler.AuthorHistory.Unknown)]
    public void AuthLinkDoesNotBanWithoutPingOrWithHistory(bool pingsOther, DiscordHandler.AuthorHistory history)
        => Assert.That(DiscordHandler.ShouldBanCheckDm("https://discord.com/oauth2/authorize?client_id=1", Author,
            pingsOther ? OtherPing : [Author], history), Is.False);

    private const ulong Current = 100, Join = 50, Old = 60, Stranger = 7;

    private static DiscordHandler.AuthorHistory Classify(
        (ulong Id, MessageType Type, ulong AuthorId)[] messages, int total, bool index = false, bool deep = false)
        => DiscordHandler.ClassifyAuthorHistory(messages, total, Current, Author, index, deep);

    [Test]
    public void OnlyJoinMessageAndCurrentIsNone()
        => Assert.That(Classify([(Join, MessageType.GuildMemberJoin, Author), (Current, MessageType.Default, Author)], 2),
            Is.EqualTo(DiscordHandler.AuthorHistory.None));

    [Test]
    public void NothingIndexedYetIsNone()
        => Assert.That(Classify([], 0), Is.EqualTo(DiscordHandler.AuthorHistory.None));

    [TestCase(MessageType.Default)]
    [TestCase(MessageType.Reply)]
    public void OtherRealMessageIsHasOther(MessageType type)
        => Assert.That(Classify([(Old, type, Author), (Current, MessageType.Default, Author)], 2),
            Is.EqualTo(DiscordHandler.AuthorHistory.HasOther));

    [Test]
    public void UnseenResultsAreHasOther()
        => Assert.That(Classify([(Join, MessageType.GuildMemberJoin, Author), (Current, MessageType.Default, Author)], 3),
            Is.EqualTo(DiscordHandler.AuthorHistory.HasOther));

    [Test]
    public void ContextMessagesOfOtherUsersDoNotCount()
        => Assert.That(Classify([(Old, MessageType.Default, Stranger), (Current, MessageType.Default, Author)], 1),
            Is.EqualTo(DiscordHandler.AuthorHistory.None));

    [Test]
    public void IndexNotAvailableIsUnknown()
    {
        Assert.That(Classify([], 0, index: true), Is.EqualTo(DiscordHandler.AuthorHistory.Unknown));
        Assert.That(Classify([], 0, deep: true), Is.EqualTo(DiscordHandler.AuthorHistory.Unknown));
    }

    [Test]
    public void PingingOnlyProtectedUsersIsSkipped()
    {
        Assert.That(DiscordHandler.AllOtherPingedProtected(Author, [Other], id => id == Other), Is.True);
        Assert.That(DiscordHandler.AllOtherPingedProtected(Author, [Other, 3], id => id == Other), Is.False, "one victim is enough");
        Assert.That(DiscordHandler.AllOtherPingedProtected(Author, [Author], _ => true), Is.False, "self ping only: nobody protected pinged");
        Assert.That(DiscordHandler.AllOtherPingedProtected(Author, [Other], _ => false), Is.False, "uncached users are not protected");
    }
}
