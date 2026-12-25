using System.Reflection;
using Coflnet.Discord;
using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Coflnet.DiscordBot.Moderation;

public class PartialUpdateTests
{
    private static SocketUserMessage Deserialize(string json, ISocketMessageChannel? channel = null, SocketUser? author = null)
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        var apiMessage = assemblies.Select(a => a.GetType("Discord.API.Message")).First(t => t != null)!;
        var resolver = assemblies.Select(a => a.GetType("Discord.Net.Converters.DiscordContractResolver")).First(t => t != null)!;
        var settings = new Newtonsoft.Json.JsonSerializerSettings { ContractResolver = (Newtonsoft.Json.Serialization.IContractResolver)Activator.CreateInstance(resolver, true)! };
        var model = Newtonsoft.Json.JsonConvert.DeserializeObject(json, apiMessage, settings)!;
        var client = new DiscordSocketClient();
        var message = (SocketUserMessage)typeof(SocketUserMessage).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single()
            .Invoke([client, 1540479250002355002UL, channel, author, global::Discord.MessageSource.User]);
        typeof(SocketUserMessage).GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(message, [null, model]);
        return message;
    }

    // Discord.Net 3.20.1 only sets Content and Timestamp when the payload carries them (decompiled SocketMessage.Update).
    [Test]
    public void PartialUpdatePayloadsAreRejectedAndFullOnesAccepted()
    {
        var partial = Deserialize("{\"id\":\"1540479250002355002\",\"channel_id\":\"2\",\"embeds\":[]}");
        var full = Deserialize("{\"id\":\"1540479250002355002\",\"channel_id\":\"2\",\"content\":\"\",\"timestamp\":\"2026-11-30T01:00:00+00:00\"}");
        Assert.Multiple(() =>
        {
            Assert.That(MessageRetention.IsCompleteUpdate(partial.Content, partial.Timestamp), Is.False);
            Assert.That(MessageRetention.IsCompleteUpdate(full.Content, full.Timestamp), Is.True);
        });
    }

    private static T Create<T>(params object[] args) =>
        (T)Activator.CreateInstance(typeof(T), BindingFlags.NonPublic | BindingFlags.Instance, null, args, null)!;

    // Link preview, pin, and an edit that adds the scam link. The bot is not connected here, so a scam check
    // that runs finds no member and logs that it did not ban.
    [TestCase("\"edited_timestamp\":null,\"embeds\":[{\"type\":\"link\",\"url\":\"https://discord.gg/complaint\"}]", false)]
    [TestCase("\"edited_timestamp\":null,\"pinned\":true", false)]
    [TestCase("\"edited_timestamp\":\"2026-11-30T01:01:00+00:00\"", true)]
    public async Task OnlyEditsAreModeratedAgain(string update, bool moderated)
    {
        var client = new DiscordSocketClient();
        var channel = Create<SocketTextChannel>(client, 2UL, Create<SocketGuild>(client, IssueEvidenceService.CoflnetGuildId));
        var message = Deserialize("{\"id\":\"1540479250002355002\",\"channel_id\":\"2\",\"content\":\"https://discord.gg/complaint\"," + update + "}",
            channel, Create<SocketUnknownUser>(client, 5UL));
        var logger = new FaqServiceTests.CapturingLogger<DiscordHandler>();
        var handler = new DiscordHandler(logger, new ConfigurationBuilder().Build(), null!, null!, null!, null!,
            new FaqService(NullLogger<FaqService>.Instance), new DisabledRetainedMessageStore());

        await (Task)typeof(DiscordHandler).GetMethod("OnMessageUpdated", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(handler, [default(Cacheable<IMessage, ulong>), message, channel])!;

        Assert.That(logger.Entries.Any(e => e.StartsWith("Invite scam signal from user 5")), Is.EqualTo(moderated));
    }
}
