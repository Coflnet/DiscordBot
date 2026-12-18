using Coflnet.DiscordBot.Moderation;
using Discord;
using NUnit.Framework;

namespace Coflnet.Discord;

public class ScreenshotPremiumTests
{
    [Test]
    public void UsesDirectOrForwardedDescription()
    {
        var forwarded = RetentionTestSupport.Snapshot(RetentionTestSupport.Message(("Content", "Selling Goldor's Leggings")));
        IUserMessage Message(string content) => RetentionTestSupport.Message(("Content", content),
            ("ForwardedMessages", new List<MessageSnapshot> { forwarded }));

        Assert.That(ScreenshotSearchCommand.FindDescription(Message("Selling Armor of Magma")), Is.EqualTo("Selling Armor of Magma"));
        Assert.That(ScreenshotSearchCommand.FindDescription(Message("   ")), Is.EqualTo("Selling Goldor's Leggings"));
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(10)]
    [TestCase(-1)]
    public async Task RechecksCachedNegativeNowAndEachMinuteUntilActive(int purchaseMinute)
    {
        var checks = 0;
        var replies = new List<Embed>();
        var result = await ScreenshotSearchCommand.WaitForPremium(
            () => Task.FromResult<DiscordAccountInfo?>(new() { UserId = "7", ExpiresAt = DateTime.UtcNow.AddMinutes(15) }),
            (account, _) =>
            {
                if (checks++ == purchaseMinute)
                    account.AccountTier = AccountTier.PREMIUM;
                return Task.CompletedTask;
            },
            embed => { replies.Add(embed); return Task.CompletedTask; }, TimeSpan.FromMilliseconds(1));

        Assert.That(checks, Is.EqualTo(purchaseMinute < 0 ? 11 : purchaseMinute + 1));
        Assert.That(result?.UserId, Is.EqualTo(purchaseMinute < 0 ? null : "7"));
        if (purchaseMinute == 0)
            Assert.That(replies, Is.Empty);
        else
        {
            Assert.That(replies[0].Description, Does.Contain("/premium").And.Contain("every minute"));
            Assert.That(replies[^1].Description, Does.Contain(purchaseMinute < 0 ? "checks have ended" : "Premium is active"));
        }
    }

    [Test]
    public async Task ExpiredTierAndTransientFailureDoNotGrantAccessOrPromptAnotherPurchase()
    {
        var checks = 0;
        var replies = new List<Embed>();
        var result = await ScreenshotSearchCommand.WaitForPremium(
            () => Task.FromResult<DiscordAccountInfo?>(new() { UserId = "7", AccountTier = AccountTier.PREMIUM, ExpiresAt = DateTime.UtcNow.AddMinutes(-1) }),
            (account, _) =>
            {
                if (++checks == 1)
                    throw new HttpRequestException();
                account.ExpiresAt = DateTime.UtcNow.AddHours(1);
                return Task.CompletedTask;
            },
            embed => { replies.Add(embed); return Task.CompletedTask; }, TimeSpan.FromMilliseconds(1));

        Assert.That(replies[0].Description, Does.Not.Contain("/premium"));
        Assert.That(checks, Is.EqualTo(2));
        Assert.That(result?.UserId, Is.EqualTo("7"));
    }

    [TestCase(null)]
    [TestCase("7")]
    public async Task UnlinkedAndActiveAccountsDoNotPoll(string? userId)
    {
        var result = await ScreenshotSearchCommand.WaitForPremium(
            () => Task.FromResult<DiscordAccountInfo?>(userId == null ? null : new() { UserId = userId, AccountTier = AccountTier.PREMIUM_PLUS, ExpiresAt = DateTime.UtcNow.AddHours(1) }),
            (_, _) => throw new AssertionException("Unexpected refresh"),
            embed => { Assert.That(embed.Description, Does.Contain("update-mc-user")); return Task.CompletedTask; }, TimeSpan.FromMilliseconds(1));

        Assert.That(result?.UserId, Is.EqualTo(userId));
    }
}
