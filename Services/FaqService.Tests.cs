using Coflnet.Discord;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

public class FaqServiceTests
{
    [Test]
    public void MatchLogNeverContainsTheMessageText()
    {
        var logger = new CapturingLogger<FaqService>();
        var service = new FaqService(logger);
        service.SetEntries(new() { new FaqEntry { Question = new() { "help" }, Answer = "ok" } });

        Assert.That(service.GetResponse("secret scam text please help"), Is.EqualTo("ok"));

        Assert.That(logger.Entries, Is.Not.Empty);
        Assert.That(logger.Entries, Has.None.Contain("secret scam text"));
        Assert.That(logger.Entries, Has.Some.Contain("help"));
    }

    internal sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add(formatter(state, exception) + " | " + string.Join(", ", (state as IEnumerable<KeyValuePair<string, object?>>)?.Select(p => $"{p.Key}={p.Value}") ?? []));
    }

    [TestCase("")]
    [TestCase("   ")]
    public void EmptyAnswerIsNeverReturned(string answer)
    {
        var service = new FaqService(NullLogger<FaqService>.Instance);
        service.SetEntries(new() { new FaqEntry { Question = new() { "help" }, Answer = answer } });

        Assert.That(service.GetResponse("need help"), Is.Null);
    }

    [Test]
    public void EmptyAnswerFallsThroughToNextMatchingEntry()
    {
        var service = new FaqService(NullLogger<FaqService>.Instance);
        service.SetEntries(new()
        {
            new FaqEntry { Question = new() { "help" }, Answer = "" },
            new FaqEntry { Question = new() { "help" }, Answer = "read the docs" }
        });

        Assert.That(service.GetResponse("need help"), Is.EqualTo("read the docs"));
    }
}
