using System.Text.RegularExpressions;

namespace Coflnet.DiscordBot.Telemetry;

/// <summary>
/// Discord puts credentials in the URL path: interaction reply tokens
/// (<c>/interactions/{id}/{token}/callback</c>, <c>/webhooks/{applicationId}/{token}/messages/@original</c>)
/// and permanent webhook tokens (<c>/webhooks/{id}/{token}</c>). Replaces only the token segment so
/// host, route, ids and the rest stay readable. Matching is intentionally generous (any API version,
/// any casing, relative or absolute, any host): an unneeded redaction is cheaper than a leaked token.
/// The host is deliberately not checked, a pre-check on it was quadratic on hostile input and skipped
/// Discord URLs that follow another URL in the same text. Keep every pattern here linear.
/// </summary>
public static class DiscordUrlRedactor
{
    public const string Replacement = "[redacted]";

    private static readonly Regex TokenSegment = new(
        @"(?<![A-Za-z0-9_])(?<route>(?:webhooks|interactions)/[^/?#\s""']+/)[^/?#\s""'<>]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Returns the text with every Discord token segment replaced; null and empty pass through.</summary>
    public static string? Redact(string? text)
    {
        if (string.IsNullOrEmpty(text) || !MayContainToken(text))
            return text;
        return TokenSegment.Replace(text, match => match.Groups["route"].Value + Replacement);
    }

    private static bool MayContainToken(string text)
        => text.Contains("webhooks", StringComparison.OrdinalIgnoreCase)
            || text.Contains("interactions", StringComparison.OrdinalIgnoreCase);
}
