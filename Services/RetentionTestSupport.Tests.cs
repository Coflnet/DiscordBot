using System.Reflection;
using Discord;

namespace Coflnet.DiscordBot.Moderation;

/// <summary>Builds Discord.Net interfaces whose getters return configured values and defaults otherwise.</summary>
public class FakeProxy : DispatchProxy
{
    public Dictionary<string, object?> Values { get; } = new();

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        var name = method!.Name;
        var key = name.StartsWith("get_") ? name[4..] : name;
        if (Values.TryGetValue(key, out var value))
            return value is Func<object?> read ? read() : value;
        var type = method.ReturnType;
        return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
    }

    public static T Create<T>(params (string Name, object? Value)[] values) where T : class
    {
        var proxy = DispatchProxy.Create<T, FakeProxy>();
        foreach (var (name, value) in values)
            ((FakeProxy)(object)proxy).Values[name] = value;
        return proxy;
    }
}

public static class RetentionTestSupport
{
    public static IUser User(ulong id, string name) => FakeProxy.Create<IUser>(("Id", id), ("Username", name));

    public static IUserMessage Message(params (string Name, object? Value)[] values)
    {
        var all = new List<(string, object?)> { ("Id", 1540479250002355002UL), ("Author", User(5, "scammer")), ("Content", "") };
        all.AddRange(values);
        return FakeProxy.Create<IUserMessage>(all.GroupBy(v => v.Item1).Select(g => g.Last()).ToArray());
    }

    public static Poll Poll(string question, params string[] answers)
    {
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        PollMedia Media(string text) => (PollMedia)Activator.CreateInstance(typeof(PollMedia), flags, null, [text, null], null)!;
        var list = answers.Select((a, i) => (PollAnswer)Activator.CreateInstance(typeof(PollAnswer), flags, null, [(uint)i, Media(a)], null)!).ToList();
        object poll = default(Poll);
        typeof(Poll).GetField("Question")!.SetValue(poll, Media(question));
        typeof(Poll).GetField("Answers")!.SetValue(poll, list);
        return (Poll)poll;
    }

    public static MessageSnapshot Snapshot(IMessage message) =>
        (MessageSnapshot)Activator.CreateInstance(typeof(MessageSnapshot), BindingFlags.NonPublic | BindingFlags.Instance, null, [message], null)!;

    public static RetainedMessage Retained(string content = "hi", long version = 0, ulong message = 1540479250002355002) => new()
    {
        ChannelId = 1540479250002355000,
        MessageId = message,
        Version = version,
        AuthorId = 1540479250002355001,
        AuthorUsername = "scammer",
        CreatedAt = DateTimeOffset.UnixEpoch.AddDays(20000),
        Content = content,
    };
}
