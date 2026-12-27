using System.Reflection;
using Discord.WebSocket;
using NUnit.Framework;

namespace Coflnet.DiscordBot.Moderation;

public class PartialUpdateTests
{
    private static SocketUserMessage Deserialize(string json)
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        var apiMessage = assemblies.Select(a => a.GetType("Discord.API.Message")).First(t => t != null)!;
        var resolver = assemblies.Select(a => a.GetType("Discord.Net.Converters.DiscordContractResolver")).First(t => t != null)!;
        var settings = new Newtonsoft.Json.JsonSerializerSettings { ContractResolver = (Newtonsoft.Json.Serialization.IContractResolver)Activator.CreateInstance(resolver, true)! };
        var model = Newtonsoft.Json.JsonConvert.DeserializeObject(json, apiMessage, settings)!;
        var client = new DiscordSocketClient();
        var message = (SocketUserMessage)typeof(SocketUserMessage).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single()
            .Invoke([client, 1540479250002355002UL, null, null, global::Discord.MessageSource.User]);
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

    [TestCase("\"edited_timestamp\":null,\"embeds\":[{\"type\":\"link\",\"url\":\"https://discord.gg/complaint\"}]", false)]
    [TestCase("\"edited_timestamp\":null,\"pinned\":true", false)]
    [TestCase("\"edited_timestamp\":\"2026-11-30T01:01:00+00:00\"", true)]
    public void OnlyEditsAreModeratedAgain(string update, bool moderated)
        => Assert.That(DiscordHandler.IsContentEdit(Deserialize("{" + update + "}")), Is.EqualTo(moderated));
}
