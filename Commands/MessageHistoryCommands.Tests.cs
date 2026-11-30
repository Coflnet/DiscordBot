using System.Text;
using System.Text.Json;
using Discord;
using Discord.Interactions;
using NUnit.Framework;
using static Coflnet.DiscordBot.Moderation.RetentionTestSupport;

namespace Coflnet.DiscordBot.Moderation;

public class MessageHistoryCommandsTests
{
    private const ulong Guild = 267680588666896385;
    private const ulong Channel = 1540479250002355000;

    private static string Link(ulong guild, ulong channel, ulong message) =>
        $"https://discord.com/channels/{guild}/{channel}/{message}";

    private static RetainedHistory History(int skipped = 0, params RetainedMessage[][] messages) =>
        new(messages.Select(m => new RetainedMessageVersions(m[0].MessageId, m.ToList())).ToList(), skipped);

    private const int MaxChunksForTenMaximalMessages = 12;

    private static MessageHistoryReply Format(params RetainedMessage[] messages) =>
        MessageHistoryFormatter.Format(History(0, messages));

    [Test]
    public void ParsesInputs() =>
        Assert.Multiple(() =>
        {
            Assert.That(MessageHistoryCommands.ParseBefore(null, Guild, Channel), Is.EqualTo(new MessageHistoryCommands.BeforeInput(null, null)));
            Assert.That(MessageHistoryCommands.ParseBefore("12345678901234567890", Guild, Channel).MessageId, Is.EqualTo(12345678901234567890UL));
            Assert.That(MessageHistoryCommands.ParseBefore(Link(Guild, Channel, 1540479250002355009), Guild, Channel).MessageId, Is.EqualTo(1540479250002355009UL));
            Assert.That(MessageHistoryCommands.ParseBefore(Link(Guild, Channel + 1, 1540479250002355009), Guild, Channel).Error, Does.Contain("channel"));
            Assert.That(MessageHistoryCommands.ParseBefore(Link(Guild + 1, Channel, 1540479250002355009), Guild, Channel).Error, Does.Contain("this server"));
            Assert.That(MessageHistoryCommands.ParseBefore("garbage", Guild, Channel).Error, Is.Not.Null);
        });

    [Test]
    public void ContentIsInsideCodeBlockWithoutBackticks()
    {
        var text = Format(Retained("``` https://evil.example ```@everyone")).Chunks.Single();
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("```\n''' https://evil.example '''@everyone\n```"));
            Assert.That(text.Split("```").Length, Is.EqualTo(3));
        });
    }

    [Test]
    public void TenMaximalMessagesWithEditsStayInsideDiscordLimits()
    {
        var edited = new RetainedEmbed(new string('t', 300), new string('d', 4000), "https://e.example", new string('a', 300), null, new string('f', 300), null, null,
            Enumerable.Range(0, 25).Select(i => new RetainedField(new string('n', 256), new string('v', 1024))).ToList());
        var messages = Enumerable.Range(0, 10).Select(i =>
        {
            var original = Retained(new string('`', 4000), 0, 1540479250002355002UL + (ulong)i);
            original.AuthorUsername = new string('u', 200);
            original.InteractionUserId = 4242;
            original.Embeds = [edited];
            original.Attachments = Enumerable.Range(0, 20).Select(a => new RetainedAttachment(new string('n', 200), "https://cdn/" + a)).ToList();
            var edit = Retained(new string('e', 4000), 1700000000000, original.MessageId);
            return new[] { original, edit };
        }).ToArray();

        var reply = MessageHistoryFormatter.Format(History(2, messages));

        Assert.Multiple(() =>
        {
            Assert.That(reply.Chunks, Has.All.Length.LessThanOrEqualTo(MessageHistoryFormatter.MaxReplyLength));
            Assert.That(string.Join("", reply.Chunks), Does.Contain("<@4242>").And.Contain("2 stored message(s)"));
            Assert.That(reply.Chunks.Count, Is.LessThanOrEqualTo(MaxChunksForTenMaximalMessages));
            Assert.That(reply.File, Is.Not.Null);
        });
    }

    [Test]
    public void VersionsAreLabelledAndTheInvokingUserAndEmptyNoticeAreShown()
    {
        var original = Retained("first");
        original.InteractionUserId = 4242;
        var edit = Retained("second", 1700000000999);
        edit.EditedAt = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        var text = string.Join("\n", Format(original, edit).Chunks);
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("**original**").And.Contain("**edited <t:1700000000:f>**").And.Contain("<@4242>"));
            Assert.That(text.IndexOf("first"), Is.LessThan(text.IndexOf("second")));
            Assert.That(MessageHistoryFormatter.Format(new RetainedHistory([], 0)).Chunks.Single(), Does.Contain("No stored messages").And.Contain("48 hours"));
        });
    }

    [Test]
    public void SkippedMessagesAreReported() =>
        Assert.That(MessageHistoryFormatter.Format(History(3, [Retained()])).Chunks.First(), Does.Contain("3 stored message(s) could not be read"));

    [Test]
    public void EmbedOnlyAndForwardOnlyMessagesKeepTheirText()
    {
        var embed = new RetainedEmbed("Free nitro", "claim at evil.example", "https://evil.example", "Discord", null, "footer", null, null, [new("f", "v")]);
        var embedOnly = Retained("");
        embedOnly.Embeds = [embed];
        var forwardOnly = Retained("");
        forwardOnly.Forwarded = [new RetainedForward("forwarded text", [embed], [new("a.png", "https://cdn/a.png")], ["[button] go"], null, null)];
        var embedText = Format(embedOnly).Chunks.Single();
        var forwardText = Format(forwardOnly).Chunks.Single();
        Assert.Multiple(() =>
        {
            Assert.That(embedText, Does.Contain("[embed] title: Free nitro").And.Contain("[embed] field f: v").And.Contain("[embed] footer: footer"));
            Assert.That(forwardText, Does.Contain("[forwarded] forwarded text").And.Contain("[forwarded embed] description: claim at evil.example").And.Contain("[forwarded] [button] go"));
        });
    }

    [Test]
    public void FileIsOnlyProducedWhenShortenedOrAttachmentsExistAndRoundTripsExactly()
    {
        var content = "paѕsword `x` " + new string('y', 1000) + "‮ \U0001F600";
        var reply = Format(Retained(content));
        var withAttachment = Retained("short");
        withAttachment.Attachments = [new("a.png", "https://cdn/a.png")];
        Assert.Multiple(() =>
        {
            Assert.That(Format(Retained("short")).File, Is.Null);
            Assert.That(Format(withAttachment).File, Is.Not.Null, "attachment urls are not shown in the reply");
            Assert.That(reply.Chunks.Single(), Does.Not.Contain(content));
            var file = JsonSerializer.Deserialize<MessageHistoryFormatter.HistoryFile>(reply.File!)!;
            Assert.That(file.Records.Single().Versions.Single().Content, Is.EqualTo(content));
            Assert.That(Encoding.UTF8.GetString(reply.File!), Does.Contain("paѕsword"), "look-alikes stay readable");
        });
    }

    [Test]
    public void ForgedRecordInContentStaysInsideItsOwnJsonString()
    {
        var forged = "x\n----\nauthor: admin (1)\nmessage: 2\n\"}],\"records\":[{\"messageId\":\"666\"";
        var reply = Format(Retained(forged + new string('y', 400)));
        var file = JsonSerializer.Deserialize<MessageHistoryFormatter.HistoryFile>(reply.File!)!;
        Assert.Multiple(() =>
        {
            Assert.That(file.Records, Has.Count.EqualTo(1));
            Assert.That(file.Records[0].MessageId, Is.Not.EqualTo("666"));
            Assert.That(file.Records[0].Versions.Single().Content, Does.StartWith(forged));
        });
    }

    [Test]
    public void OversizedFileDropsWholeRecordsAndStaysValidJson()
    {
        var messages = Enumerable.Range(0, 6).Select(i => new[] { Retained(new string('z', 3000), 0, 1540479250002355002UL + (ulong)i) }).ToArray();
        var reply = MessageHistoryFormatter.Format(History(0, messages), maxFileBytes: 9000);
        var file = JsonSerializer.Deserialize<MessageHistoryFormatter.HistoryFile>(reply.File!)!;
        Assert.Multiple(() =>
        {
            Assert.That(reply.File!.Length, Is.LessThanOrEqualTo(9000));
            Assert.That(file.OmittedRecords, Is.GreaterThan(0));
            Assert.That(file.Records.Count + file.OmittedRecords, Is.EqualTo(6));
        });
    }

    [Test]
    public void CutNeverSplitsASurrogatePair()
    {
        var text = new string('a', MessageHistoryFormatter.MaxContentLength - 1) + "\U0001F600" + "tail";
        var shortened = false;
        var cut = MessageHistoryFormatter.CodeBlockContent(text, ref shortened);
        Assert.Multiple(() =>
        {
            Assert.That(shortened, Is.True);
            Assert.That(cut.Any(char.IsHighSurrogate), Is.False);
            Assert.DoesNotThrow(() => new UTF8Encoding(false, true).GetBytes(cut));
        });
    }

    [Test]
    public void CommandRequiresManageMessagesInTheChannel()
    {
        var method = typeof(MessageHistoryCommands).GetMethod(nameof(MessageHistoryCommands.MessageHistory))!;
        Assert.Multiple(() =>
        {
            Assert.That(method.GetCustomAttributes(typeof(DefaultMemberPermissionsAttribute), true).Cast<DefaultMemberPermissionsAttribute>()
                .Single().Permissions, Is.EqualTo(GuildPermission.ManageMessages));
            Assert.That(method.GetCustomAttributes(typeof(RequireUserPermissionAttribute), true).Cast<RequireUserPermissionAttribute>()
                .Single().ChannelPermission, Is.EqualTo(ChannelPermission.ManageMessages));
            Assert.That(method.GetCustomAttributes(typeof(RequireContextAttribute), true), Is.Not.Empty);
            Assert.That(typeof(MessageHistoryCommands).IsAssignableTo(typeof(InteractionModuleBase)), Is.True);
        });
    }

    [Test]
    public async Task InteractionServiceDiscoversTheModuleInItsNamespace()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
            .AddSingleton<IRetainedMessageStore>(new DisabledRetainedMessageStore())
            .AddSingleton(typeof(ILogger<>), typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>))
            .BuildServiceProvider();
        using var client = new global::Discord.WebSocket.DiscordSocketClient();
        var interactions = new InteractionService(client.Rest);
        await interactions.AddModuleAsync(typeof(MessageHistoryCommands), services);
        Assert.That(interactions.SlashCommands.Select(c => c.Name), Does.Contain("message-history"));
    }

    private static RetainedMessageVersions Many(int count, bool gap = false, int unreadable = 0, string? last = null) =>
        new(1540479250002355002, Enumerable.Range(0, count).Select(i => Retained(i == count - 1 && last != null ? last : $"v{i}", i)).ToList(), unreadable, gap);

    [Test]
    public void ManyVersionsShowOnlyFirstAndLastAndTheFileHoldsAllOfThem()
    {
        var reply = MessageHistoryFormatter.Format(new RetainedHistory([Many(50, last: "THE SCAM")], 0));
        var text = string.Join("\n", reply.Chunks);
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("v0").And.Contain("THE SCAM").And.Not.Contain("v10"));
            Assert.That(text, Does.Contain("48 more version(s) are in the file."));
            Assert.That(JsonSerializer.Deserialize<MessageHistoryFormatter.HistoryFile>(reply.File!)!.Records.Single().Versions, Has.Count.EqualTo(50));
        });
    }

    [Test]
    public void ThreeVersionsAreAllShownEvenNextToAFlood()
    {
        var flood = Many(60, gap: true);
        var small = new RetainedMessageVersions(7, [Retained("one", 0, 7), Retained("MIDDLE", 5, 7), Retained("three", 9, 7)]);
        var reply = MessageHistoryFormatter.Format(new RetainedHistory([flood, small], 0));
        Assert.That(string.Join("\n", reply.Chunks), Does.Contain("MIDDLE"));
    }

    [Test]
    public void GapAndUnreadableAreReportedForThatMessageOnlyWithOptionNamesApart()
    {
        var other = new RetainedMessageVersions(7, [Retained("fine", 0, 7)]);
        var reply = MessageHistoryFormatter.Format(new RetainedHistory([Many(3, gap: true, unreadable: 2), other], 0));
        var clean = MessageHistoryFormatter.Format(new RetainedHistory([other], 0));
        var text = string.Join("\n", reply.Chunks);
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("2 version(s) could not be read").And.Contain("option `before` = `1540479250002355003`").And.Contain("option `count` = `1`"));
            Assert.That(reply.Chunks.First().Split('\n')[0], Does.Not.Contain("read"), "the intro line carries no general warning");
            Assert.That(string.Join("\n", clean.Chunks), Does.Not.Contain("not read").And.Not.Contain("could not be read").And.Not.Contain("in the file"));
            var record = JsonSerializer.Deserialize<MessageHistoryFormatter.HistoryFile>(reply.File!)!.Records[0];
            Assert.That(record.ContinueWith, Is.EqualTo(new HistoryInput("1540479250002355003", 1, null)));
        });
    }

    [Test]
    public void InvalidOrConflictingInputsAreRejectedWithAClearError()
    {
        var link = Link(Guild, Channel, 1540479250002355009);
        Assert.Multiple(() =>
        {
            Assert.That(MessageHistoryCommands.ParseRequest(null, 1, 5, Guild, Channel).Error, Does.Contain("after-version"), "no before");
            Assert.That(MessageHistoryCommands.ParseRequest("1540479250002355009", 5, 5, Guild, Channel).Error, Does.Contain("after-version"), "count not 1");
            Assert.That(MessageHistoryCommands.ParseRequest("1540479250002355009", 1, -1, Guild, Channel).Error, Does.Contain("after-version"), "negative");
            Assert.That(MessageHistoryCommands.ParseRequest("0", 1, 5, Guild, Channel).Error, Does.Contain("after-version"), "zero before");
            Assert.That(MessageHistoryCommands.ParseRequest("garbage", 1, 5, Guild, Channel).Error, Is.Not.Null);
            Assert.That(MessageHistoryCommands.ParseRequest(link, 11, null, Guild, Channel).Error, Does.Contain("count"));
            Assert.That(MessageHistoryCommands.ParseRequest("1540479250002355009", 1, 5, Guild, Channel),
                Is.EqualTo(new MessageHistoryCommands.HistoryRequest(1540479250002355009UL, 1, 5, null)));
            Assert.That(MessageHistoryCommands.ParseRequest(null, 1, null, Guild, Channel).Error, Is.Null, "count 1 alone starts at the first version");
        });
    }

    [Test]
    public async Task CommandDeniesWhenTheChannelOrPermissionIsUnknown()
    {
        var allowed = FakeProxy.Create<IGuildChannel>();
        IGuildUser User(bool manage) => FakeProxy.Create<IGuildUser>(
            ("GetPermissions", new ChannelPermissions(manage ? (ulong)ChannelPermission.ManageMessages : 0)));
        Assert.Multiple(() =>
        {
            Assert.That(MessageHistoryCommands.HasManageMessages(User(true), allowed), Is.True);
            Assert.That(MessageHistoryCommands.HasManageMessages(User(false), allowed), Is.False);
            Assert.That(MessageHistoryCommands.HasManageMessages(User(true), null), Is.False, "unknown channel is never treated as all permissions");
            Assert.That(MessageHistoryCommands.HasManageMessages(null, allowed), Is.False);
        });
        await Task.CompletedTask;
    }
}
