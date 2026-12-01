using Discord;
using NUnit.Framework;

namespace Coflnet.DiscordBot.Telemetry;

public class DiscordLogForwarderTests
{
    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Text, Exception? Exception)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception), exception));
    }

    [Test]
    public void RateLimitWarningDoesNotLogTheInteractionToken()
    {
        var logger = new CapturingLogger();
        // Same text as Discord.Net 3.20.1 BaseDiscordClient builds for the Rest logger.
        var message = new LogMessage(LogSeverity.Warning, "Rest",
            "Rate limit triggered: POST interactions/123456789012345678/FAKEtokenSECRET_abc/callback Remaining: 2s (Bucket: abc)");

        DiscordLogForwarder.Forward(logger, message);

        var entry = logger.Entries.Single();
        Assert.That(entry.Level, Is.EqualTo(LogLevel.Warning));
        Assert.That(entry.Text, Does.Not.Contain("FAKEtokenSECRET"));
        Assert.That(entry.Text, Is.EqualTo("[Discord:Rest] Rate limit triggered: POST interactions/123456789012345678/[redacted]/callback Remaining: 2s (Bucket: abc)"));
    }

    [Test]
    public void WebhookEndpointAndExceptionAreKept()
    {
        var logger = new CapturingLogger();
        var exception = new InvalidOperationException("boom");

        DiscordLogForwarder.Forward(logger, new LogMessage(LogSeverity.Error, "Rest",
            "PATCH webhooks/123/FAKEtokenSECRET_abc/messages/@original?wait=true: 5 ms", exception));

        var entry = logger.Entries.Single();
        Assert.That(entry.Level, Is.EqualTo(LogLevel.Error));
        Assert.That(entry.Text, Does.Contain("webhooks/123/[redacted]/messages/@original?wait=true"));
        Assert.That(entry.Exception, Is.SameAs(exception));
    }

    [Test]
    public void MessagesWithoutTextAreForwarded()
    {
        var logger = new CapturingLogger();
        DiscordLogForwarder.Forward(logger, new LogMessage(LogSeverity.Info, "Gateway", null, new Exception("x")));
        Assert.That(logger.Entries.Single().Level, Is.EqualTo(LogLevel.Information));
    }
}
