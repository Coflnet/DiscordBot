using Discord;

namespace Coflnet.DiscordBot.Telemetry;

/// <summary>
/// Forwards Discord.Net log messages to ILogger. Discord.Net's Rest logger writes the request endpoint,
/// e.g. "Rate limit triggered: POST interactions/{id}/{token}/callback" at Warning, and that goes to Loki.
/// </summary>
public static class DiscordLogForwarder
{
    public static void Forward(ILogger logger, LogMessage message)
    {
        var level = message.Severity switch
        {
            LogSeverity.Critical => LogLevel.Critical,
            LogSeverity.Error => LogLevel.Error,
            LogSeverity.Warning => LogLevel.Warning,
            LogSeverity.Info => LogLevel.Information,
            LogSeverity.Verbose => LogLevel.Debug,
            LogSeverity.Debug => LogLevel.Trace,
            _ => LogLevel.Information
        };
        // Discord.Net's own exceptions (HttpException, RateLimitedException) do not carry the endpoint in
        // their text, so the exception is passed on untouched.
        logger.Log(level, message.Exception, "[Discord:{source}] {message}", message.Source, DiscordUrlRedactor.Redact(message.Message));
    }
}
