using System.Diagnostics.CodeAnalysis;
using Octokit;

/// <summary>
/// GitHub clients for /issue, one per Discord user that connected a token, built once at startup.
/// Tokens come from the <c>GitHubTokens</c> section keyed by Discord user id (<c>GitHubTokens__&lt;discordId&gt;</c>).
/// </summary>
public class GitHubClientProvider
{
    // Original operator: keeps working with the bot-wide GitHubToken when not listed in GitHubTokens.
    internal const ulong LegacyOperatorId = 267680402594988033;
    public const string SectionName = "GitHubTokens";

    readonly IReadOnlyDictionary<ulong, GitHubClient> clients;

    public GitHubClientProvider(IConfiguration configuration)
    {
        clients = ParseTokens(configuration.GetSection(SectionName).GetChildren().Select(c => (c.Key, c.Value)), configuration["GitHubToken"])
            .ToDictionary(entry => entry.Key, entry => new GitHubClient(new ProductHeaderValue("CoflnetBot"))
            {
                Credentials = new Credentials(entry.Value)
            });
    }

    public bool TryGet(ulong discordUserId, [NotNullWhen(true)] out GitHubClient? client) => clients.TryGetValue(discordUserId, out client);

    internal static IReadOnlyDictionary<ulong, string> ParseTokens(IEnumerable<(string Key, string? Value)> entries, string? legacyToken)
    {
        var tokens = new Dictionary<ulong, string>();
        foreach (var (key, value) in entries)
            if (ulong.TryParse(key, out var userId) && !string.IsNullOrWhiteSpace(value))
                tokens[userId] = value.Trim();
        if (!tokens.ContainsKey(LegacyOperatorId) && !string.IsNullOrWhiteSpace(legacyToken))
            tokens[LegacyOperatorId] = legacyToken.Trim();
        return tokens;
    }
}
