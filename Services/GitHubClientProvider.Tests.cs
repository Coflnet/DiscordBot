using NUnit.Framework;

public class GitHubClientProviderTests
{
    [Test]
    public void TokensAreKeyedByDiscordUserId()
    {
        var tokens = GitHubClientProvider.ParseTokens(new (string, string?)[]
        {
            ("111111111111111111", "token-a"),
            ("222222222222222222", " token-b "),
            ("not-a-user", "token-c"),
            ("333333333333333333", " "),
        }, null);

        Assert.That(tokens, Is.EquivalentTo(new Dictionary<ulong, string>
        {
            [111111111111111111] = "token-a",
            [222222222222222222] = "token-b",
        }));
    }

    [Test]
    public void LegacyTokenOnlyFillsInForTheOriginalOperator()
    {
        var fallback = GitHubClientProvider.ParseTokens(Array.Empty<(string, string?)>(), "legacy");
        var own = GitHubClientProvider.ParseTokens(new (string, string?)[] { (GitHubClientProvider.LegacyOperatorId.ToString(), "own") }, "legacy");
        var none = GitHubClientProvider.ParseTokens(Array.Empty<(string, string?)>(), "");

        Assert.Multiple(() =>
        {
            Assert.That(fallback, Is.EquivalentTo(new Dictionary<ulong, string> { [GitHubClientProvider.LegacyOperatorId] = "legacy" }));
            Assert.That(own[GitHubClientProvider.LegacyOperatorId], Is.EqualTo("own"));
            Assert.That(none, Is.Empty);
        });
    }
}
