using System.Diagnostics;
using System.Text;
using NUnit.Framework;

namespace Coflnet.DiscordBot.Telemetry;

public class DiscordUrlRedactorTests
{
    private const string Tok = "FAKEtoken-abc_DEF.123";

    [TestCase("https://discord.com/api/v10/webhooks/123/" + Tok, "https://discord.com/api/v10/webhooks/123/[redacted]")]
    [TestCase("https://discord.com/api/webhooks/123/" + Tok, "https://discord.com/api/webhooks/123/[redacted]")]
    [TestCase("https://discord.com/webhooks/123/" + Tok, "https://discord.com/webhooks/123/[redacted]")]
    [TestCase("https://discord.com/api/v9/webhooks/123/" + Tok + "/messages/@original", "https://discord.com/api/v9/webhooks/123/[redacted]/messages/@original")]
    [TestCase("https://discord.com/api/v10/webhooks/123/" + Tok + "/messages/456", "https://discord.com/api/v10/webhooks/123/[redacted]/messages/456")]
    [TestCase("https://discord.com/api/v10/webhooks/123/" + Tok + "/slack", "https://discord.com/api/v10/webhooks/123/[redacted]/slack")]
    [TestCase("https://discord.com/api/v10/webhooks/123/" + Tok + "/github?wait=true", "https://discord.com/api/v10/webhooks/123/[redacted]/github?wait=true")]
    [TestCase("https://discord.com/api/v10/webhooks/123/" + Tok + "?thread_id=9&wait=true", "https://discord.com/api/v10/webhooks/123/[redacted]?thread_id=9&wait=true")]
    [TestCase("https://discord.com/api/v10/webhooks/123/" + Tok + "#frag", "https://discord.com/api/v10/webhooks/123/[redacted]#frag")]
    [TestCase("https://discord.com/api/v10/interactions/123/" + Tok + "/callback", "https://discord.com/api/v10/interactions/123/[redacted]/callback")]
    [TestCase("https://canary.discord.com/api/v10/webhooks/123/" + Tok, "https://canary.discord.com/api/v10/webhooks/123/[redacted]")]
    [TestCase("https://ptb.discord.com/api/v10/webhooks/123/" + Tok, "https://ptb.discord.com/api/v10/webhooks/123/[redacted]")]
    [TestCase("https://discordapp.com/api/webhooks/123/" + Tok, "https://discordapp.com/api/webhooks/123/[redacted]")]
    [TestCase("https://canary.discordapp.com/api/webhooks/123/" + Tok, "https://canary.discordapp.com/api/webhooks/123/[redacted]")]
    [TestCase("http://discord.com:443/api/v10/webhooks/123/" + Tok, "http://discord.com:443/api/v10/webhooks/123/[redacted]")]
    [TestCase("HTTPS://DISCORD.COM/API/V10/WEBHOOKS/123/" + Tok, "HTTPS://DISCORD.COM/API/V10/WEBHOOKS/123/[redacted]")]
    [TestCase("https://discord.com/api/v10/webhooks/123/tok%2Fen%2B%3D%25zz", "https://discord.com/api/v10/webhooks/123/[redacted]")]
    [TestCase("/api/v10/webhooks/123/" + Tok, "/api/v10/webhooks/123/[redacted]")]
    [TestCase("/api/v10/webhooks/123/" + Tok + "/messages/@original", "/api/v10/webhooks/123/[redacted]/messages/@original")]
    [TestCase("/webhooks/123/" + Tok, "/webhooks/123/[redacted]")]
    [TestCase("webhooks/123/" + Tok, "webhooks/123/[redacted]")]
    [TestCase("interactions/123/" + Tok + "/callback", "interactions/123/[redacted]/callback")]
    [TestCase("Webhooks/123/" + Tok, "Webhooks/123/[redacted]")]
    [TestCase("Rate limit triggered: webhooks/123/" + Tok + " (retry in 2s)", "Rate limit triggered: webhooks/123/[redacted] (retry in 2s)")]
    [TestCase("https://example.com/webhooks/123/" + Tok, "https://example.com/webhooks/123/[redacted]")]
    [TestCase("https://discord.com.evil.example/api/webhooks/123/" + Tok, "https://discord.com.evil.example/api/webhooks/123/[redacted]")]
    [TestCase("https://a.example/x,https://discord.com/api/webhooks/1/" + Tok, "https://a.example/x,https://discord.com/api/webhooks/1/[redacted]")]
    [TestCase("https://proxy.example/https://discord.com/api/webhooks/1/" + Tok, "https://proxy.example/https://discord.com/api/webhooks/1/[redacted]")]
    [TestCase("/api/v10/webhooks/123/[redacted]/messages/@original", "/api/v10/webhooks/123/[redacted]/messages/@original")]
    public void TokenSegmentIsReplacedAndTheRestKept(string input, string expected)
    {
        Assert.That(DiscordUrlRedactor.Redact(input), Is.EqualTo(expected));
    }

    [TestCase("https://discord.com/api/v10/webhooks/123")]
    [TestCase("https://discord.com/api/v10/webhooks/123/")]
    [TestCase("https://discord.com/api/v10/channels/123/webhooks")]
    [TestCase("https://discord.com/api/v10/channels/123/messages")]
    [TestCase("https://discord.com/api/v10/gateway/bot")]
    [TestCase("/api/v10/interactions")]
    [TestCase("https://api.github.com/repos/o/r/hooks")]
    [TestCase("plain text")]
    [TestCase("")]
    public void ValuesWithoutADiscordTokenStayUnchanged(string input)
    {
        Assert.That(DiscordUrlRedactor.Redact(input), Is.EqualTo(input));
    }

    [Test]
    public void NullStaysNull() => Assert.That(DiscordUrlRedactor.Redact(null), Is.Null);

    [Test]
    public void EveryTokenInAMessageIsReplaced()
    {
        var redacted = DiscordUrlRedactor.Redact($"a webhooks/1/{Tok} b interactions/2/{Tok}/callback");
        Assert.That(redacted, Is.EqualTo("a webhooks/1/[redacted] b interactions/2/[redacted]/callback"));
    }

    [Test]
    public void ProcessorRedactsTagsDisplayNameAndStatusDescription()
    {
        using var source = new ActivitySource("redaction-unit");
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "redaction-unit",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        using var activity = source.StartActivity("POST webhooks/1/" + Tok)!;
        activity.SetTag("url.full", $"https://discord.com/api/v10/webhooks/1/{Tok}/messages/@original");
        activity.SetTag("http.url", $"https://discord.com/api/v10/webhooks/1/{Tok}");
        activity.SetTag("count", 3);
        activity.SetStatus(ActivityStatusCode.Error, "failed webhooks/1/" + Tok);
        activity.Stop();

        new DiscordTokenRedactionProcessor().OnEnd(activity);

        Assert.That(activity.GetTagItem("url.full"), Is.EqualTo("https://discord.com/api/v10/webhooks/1/[redacted]/messages/@original"));
        Assert.That(activity.GetTagItem("http.url"), Is.EqualTo("https://discord.com/api/v10/webhooks/1/[redacted]"));
        Assert.That(activity.GetTagItem("count"), Is.EqualTo(3));
        Assert.That(activity.DisplayName, Is.EqualTo("POST webhooks/1/[redacted]"));
        Assert.That(activity.Status, Is.EqualTo(ActivityStatusCode.Error));
        Assert.That(activity.StatusDescription, Is.EqualTo("failed webhooks/1/[redacted]"));
    }

    private static string Repeat(string part, int totalLength)
    {
        var builder = new StringBuilder(totalLength + part.Length);
        while (builder.Length < totalLength)
            builder.Append(part);
        return builder.ToString();
    }

    private static IEnumerable<TestCaseData> HostileInputs()
    {
        foreach (var size in new[] { 30_000, 300_000 })
        {
            // the User-Agent shaped input that made the old absolute-URL pattern quadratic
            yield return new TestCaseData("http://" + new string('a', size) + " webhooks").SetName($"UserAgentWithLongHost({size})");
            yield return new TestCaseData(Repeat("webhooks/", size)).SetName($"RepeatedRoutePrefix({size})");
            yield return new TestCaseData(Repeat("webhooks/a/", size)).SetName($"RepeatedRouteWithId({size})");
            yield return new TestCaseData(Repeat("interactions/", size)).SetName($"RepeatedInteractions({size})");
            yield return new TestCaseData("webhooks/" + new string('a', size)).SetName($"LongIdWithoutSlash({size})");
            yield return new TestCaseData(new string('x', size) + " webhooks/1").SetName($"LongTextEndingInNearMiss({size})");
            yield return new TestCaseData(Repeat("/webhooks/1", size)).SetName($"RepeatedSlashRoutes({size})");
        }
    }

    // No regex timeout on purpose: RegexMatchTimeoutException could escape from OnEnd into Activity.Stop().
    // Linear input takes a few ms; the generous limit only trips on a quadratic or worse pattern.
    [TestCaseSource(nameof(HostileInputs))]
    public void HostileInputIsRedactedInLinearTime(string input)
    {
        var watch = Stopwatch.StartNew();
        DiscordUrlRedactor.Redact(input);
        watch.Stop();
        TestContext.WriteLine($"{input.Length} chars took {watch.ElapsedMilliseconds} ms");
        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)), $"{input.Length} chars took {watch.ElapsedMilliseconds} ms");
    }
}
