using Discord;
using NUnit.Framework;
using static Coflnet.DiscordBot.Moderation.RetentionTestSupport;

namespace Coflnet.DiscordBot.Moderation;

public class MessageRetentionTests
{
    private const ulong Self = 99;

    private static RetentionCandidate Valid() => new(IssueEvidenceService.CoflnetGuildId, 5, Self,
        MessageType.Default, false, false, null, true);

    [Test]
    public void RetainsOrdinaryUserMessagesAndMessagesOfOtherBots() =>
        Assert.Multiple(() =>
        {
            Assert.That(MessageRetention.ShouldRetain(Valid()), Is.True);
            Assert.That(MessageRetention.ShouldRetain(Valid() with { Type = MessageType.Reply }), Is.True);
            Assert.That(MessageRetention.ShouldRetain(Valid() with { AuthorId = 6 }), Is.True);
        });

    private static IMessage BotMessage(ulong authorId) =>
        Message(("Author", FakeProxy.Create<IUser>(("Id", authorId), ("Username", "otherbot"), ("IsBot", true))), ("Type", MessageType.Default));

    [Test]
    public void AnotherBotIsRetainedThisBotIsNotThroughTheRealCandidateMapping() =>
        Assert.Multiple(() =>
        {
            var guild = IssueEvidenceService.CoflnetGuildId;
            Assert.That(MessageRetention.ShouldRetain(MessageRetention.CandidateOf(BotMessage(6), guild, Self, null, true)), Is.True, "another bot");
            Assert.That(MessageRetention.ShouldRetain(MessageRetention.CandidateOf(BotMessage(Self), guild, Self, null, true)), Is.False, "this bot");
        });

    [Test]
    public void RejectsEachViolatedRule() =>
        Assert.Multiple(() =>
        {
            Assert.That(MessageRetention.ShouldRetain(Valid() with { GuildId = null }), Is.False, "dm");
            Assert.That(MessageRetention.ShouldRetain(Valid() with { GuildId = 1 }), Is.False, "other guild");
            Assert.That(MessageRetention.ShouldRetain(Valid() with { Type = MessageType.GuildMemberJoin }), Is.False, "system");
            Assert.That(MessageRetention.ShouldRetain(Valid() with { AuthorId = Self }), Is.False, "self");
            Assert.That(MessageRetention.ShouldRetain(Valid() with { AuthorId = 0 }), Is.False, "unknown author of an uncached update");
            Assert.That(MessageRetention.ShouldRetain(Valid() with { IsEphemeral = true }), Is.False, "ephemeral");
            Assert.That(MessageRetention.ShouldRetain(Valid() with { IsPublicChannel = false }), Is.False, "private channel");
        });

    [Test]
    public void WebhooksAreRetainedOnlyWithInteractionMetadata() =>
        Assert.Multiple(() =>
        {
            Assert.That(MessageRetention.ShouldRetain(Valid() with { IsWebhook = true }), Is.False);
            Assert.That(MessageRetention.ShouldRetain(Valid() with { IsWebhook = true, InteractionUserId = 7 }), Is.True);
        });

    // role view, view overwrite, role connect, connect overwrite, voice, expected
    [TestCase(true, null, false, null, false, true)]
    [TestCase(false, null, true, null, false, false)]
    [TestCase(true, PermValue.Deny, true, null, false, false)]
    [TestCase(false, PermValue.Allow, false, null, false, true)]
    [TestCase(true, PermValue.Inherit, false, null, false, true)]
    [TestCase(true, null, false, null, true, false)]
    [TestCase(true, null, true, null, true, true)]
    [TestCase(true, null, true, PermValue.Deny, true, false)]
    [TestCase(true, null, false, PermValue.Allow, true, true)]
    [TestCase(false, null, true, PermValue.Allow, true, false)]
    public void EveryoneNeedsViewAndForVoiceAlsoConnect(bool roleView, PermValue? view, bool roleConnect, PermValue? connect, bool voice, bool expected) =>
        Assert.That(MessageRetention.EveryoneCanRead(voice, roleView, view, roleConnect, connect), Is.EqualTo(expected));

    [Test]
    public void OnlyEditsAndFinishedAppResponsesAreNewStates()
    {
        var edited = new DateTimeOffset(2026, 11, 30, 12, 0, 0, 123, TimeSpan.Zero);
        Assert.Multiple(() =>
        {
            Assert.That(MessageRetention.AcceptsUpdate(edited, false, null), Is.True, "edit");
            Assert.That(MessageRetention.AcceptsUpdate(null, true, MessageFlags.None), Is.True, "completed deferred response");
            Assert.That(MessageRetention.AcceptsUpdate(null, true, MessageFlags.Loading), Is.False, "placeholder");
            Assert.That(MessageRetention.AcceptsUpdate(edited, true, MessageFlags.Loading), Is.False, "placeholder");
            Assert.That(MessageRetention.AcceptsUpdate(null, false, null), Is.False, "link preview or pin");
        });
    }

    [Test]
    public void PartialUpdatesAreRejected() =>
        Assert.Multiple(() =>
        {
            Assert.That(MessageRetention.IsCompleteUpdate(null, DateTimeOffset.UtcNow), Is.False, "no content");
            Assert.That(MessageRetention.IsCompleteUpdate("x", new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero)), Is.False, "no timestamp");
            Assert.That(MessageRetention.IsCompleteUpdate("", DateTimeOffset.UtcNow), Is.True, "empty but present content");
        });

    [Test]
    public void LabelsDistinguishOriginalPlaceholderEditAndAppResponse()
    {
        var edited = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        Assert.Multiple(() =>
        {
            Assert.That(Retained().VersionLabel, Is.EqualTo("original"));
            Assert.That(new RetainedMessage { IsPlaceholder = true }.VersionLabel, Is.EqualTo("placeholder for an app response"));
            Assert.That(new RetainedMessage { Version = 5, EditedAt = edited }.VersionLabel, Is.EqualTo($"edited <t:{edited.ToUnixTimeSeconds()}:f>"));
            Assert.That(new RetainedMessage { Version = 5 }.VersionLabel, Is.EqualTo("update (app response)"));
        });
    }

    [Test]
    public void LoadingCreateIsMarkedAsPlaceholderAndEditTimeComesFromThePayload()
    {
        var edited = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var loading = MessageRetention.ToRetained(1, 2, Message(("Flags", (MessageFlags?)MessageFlags.Loading)), null);
        var edit = MessageRetention.ToRetained(1, 2, Message(("EditedTimestamp", (DateTimeOffset?)edited)), null, 99);
        Assert.Multiple(() =>
        {
            Assert.That(loading.IsPlaceholder, Is.True);
            Assert.That(edit.EditedAt, Is.EqualTo(edited));
            Assert.That(edit.Version, Is.EqualTo(99));
        });
    }

    [Test]
    public void OneOddSectionNeverLosesTheRest()
    {
        var failing = new Func<object?>(() => throw new InvalidOperationException("odd"));
        var sections = new List<string>();
        var message = Message(("Content", "kept text"), ("Embeds", failing), ("Components", failing), ("Stickers", failing), ("Poll", failing),
            ("Attachments", new List<IAttachment> { FakeProxy.Create<IAttachment>(("Filename", "a.png"), ("Url", "https://cdn/a.png")) }),
            ("ForwardedMessages", failing));

        var retained = MessageRetention.ToRetained(1, 2, message, null, onSectionError: (section, _) => sections.Add(section));

        Assert.Multiple(() =>
        {
            Assert.That(retained.Content, Is.EqualTo("kept text"));
            Assert.That(retained.Attachments, Has.Count.EqualTo(1));
            Assert.That(sections, Is.SupersetOf(new[] { "embeds", "components", "stickers", "poll", "forwards" }));
        });
    }

    [Test]
    public void ForwardSnapshotsAreStoredWithTheirText()
    {
        var snapshot = Message(("Content", "forwarded scam"), ("Author", null),
            ("Attachments", new List<IAttachment> { FakeProxy.Create<IAttachment>(("Filename", "a.png"), ("Url", "https://cdn/a.png")) }));
        var message = Message(("ForwardedMessages", new List<MessageSnapshot> { Snapshot(snapshot) }),
            ("Reference", new MessageReference(11, 22, 33, null, MessageReferenceType.Forward)));

        var retained = MessageRetention.ToRetained(1, 2, message, null);

        Assert.Multiple(() =>
        {
            Assert.That(retained.Forwarded.Single().Content, Is.EqualTo("forwarded scam"));
            Assert.That(retained.Forwarded.Single().AuthorId, Is.Null);
            Assert.That(retained.Forwarded.Single().Attachments.Single(), Is.EqualTo(new RetainedAttachment("a.png", "https://cdn/a.png")));
            Assert.That(retained.ForwardOriginChannelId, Is.EqualTo(22));
            Assert.That(retained.ForwardOriginMessageId, Is.EqualTo(11));
        });
    }

    [Test]
    public void ForwardWithoutSnapshotsGetsThePlaceholderAndPlainRepliesDoNot()
    {
        var forward = MessageRetention.ToRetained(1, 2,
            Message(("Reference", new MessageReference(11, 22, 33, null, MessageReferenceType.Forward))), null);
        var reply = MessageRetention.ToRetained(1, 2, Message(("Reference", new MessageReference(11, 22, 33))), null);
        Assert.Multiple(() =>
        {
            Assert.That(forward.Forwarded.Single().Content, Does.Contain("without a delivered snapshot"));
            Assert.That(reply.Forwarded, Is.Empty);
            Assert.That(reply.ForwardOriginMessageId, Is.Null);
        });
    }

    [Test]
    public void ButtonLabelsAndUrlsOfClassicComponentsAreKept()
    {
        var components = new ComponentBuilder().WithButton("Claim nitro", style: ButtonStyle.Link, url: "https://evil.example/claim").Build();
        var retained = MessageRetention.ToRetained(1, 2, Message(("Components", components.Components)), null);
        Assert.That(retained.Extras, Has.Some.EqualTo("[button] Claim nitro https://evil.example/claim"));
    }

    [Test]
    public void ComponentsV2TextIsFoundRecursively()
    {
        var components = new ComponentBuilderV2()
            .WithContainer(new ContainerBuilder().WithTextDisplay("nested scam text")).Build();
        var retained = MessageRetention.ToRetained(1, 2, Message(("Components", components.Components)), null);
        Assert.That(retained.Extras, Has.Some.EqualTo("[text] nested scam text"));
    }

    [Test]
    public void PollQuestionAndAnswersAreKept()
    {
        var retained = MessageRetention.ToRetained(1, 2, Message(("Poll", Poll("Win money?", "yes", "also yes"))), null);
        Assert.That(retained.Extras, Is.EqualTo(new[] { "[poll question] Win money?", "[poll answer] yes", "[poll answer] also yes" }));
    }

    [Test]
    public void StickerNamesAreKept()
    {
        var sticker = FakeProxy.Create<IStickerItem>(("Name", "free-nitro"));
        var retained = MessageRetention.ToRetained(1, 2, Message(("Stickers", new List<IStickerItem> { sticker })), null);
        Assert.That(retained.Extras, Is.EqualTo(new[] { "[sticker] free-nitro" }));
    }

    [Test]
    public void EmbedImageThumbnailAndAuthorUrlsAreKept()
    {
        var embed = new EmbedBuilder().WithTitle("t").WithAuthor("n", url: "https://author.example")
            .WithImageUrl("https://image.example/i.png").WithThumbnailUrl("https://thumb.example/t.png").Build();
        var embeds = MessageRetention.ToEmbeds([embed]);
        Assert.Multiple(() =>
        {
            Assert.That(embeds.Single().AuthorUrl, Is.EqualTo("https://author.example"));
            Assert.That(embeds.Single().ImageUrl, Is.EqualTo("https://image.example/i.png"));
            Assert.That(embeds.Single().ThumbnailUrl, Is.EqualTo("https://thumb.example/t.png"));
        });
    }

    [Test]
    public void UpdateWithoutAuthorAndWithoutContentFailsClosedAndNeverThrows()
    {
        var unknown = Message(("Author", User(0, "")), ("Content", null));
        Assert.DoesNotThrow(() => MessageRetention.ToRetained(1, 2, unknown, null, 5));
        Assert.That(MessageRetention.ShouldRetain(Valid() with { AuthorId = 0 }), Is.False);
    }
}
