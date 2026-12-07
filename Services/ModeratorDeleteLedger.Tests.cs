using Coflnet.Discord;
using NUnit.Framework;

public class ModeratorDeleteLedgerTests
{
    private const ulong Guild = 1, X = 10, Y = 11;
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static DeleteAuditEntry E(ulong id, ulong target, int count) => new(id, target, count);

    private static ModeratorDeleteLedger Baselined()
    {
        var ledger = new ModeratorDeleteLedger();
        ledger.Observe(Guild, [E(100, 99, 1)], T0);
        return ledger;
    }

    [Test]
    public void FirstObserveIsConservativeForPresentTargets()
    {
        var ledger = new ModeratorDeleteLedger();
        ledger.Observe(Guild, [E(1, X, 1)], T0);
        Assert.That(ledger.WasModeratedSince(Guild, X, T0), Is.True);
        Assert.That(ledger.WasModeratedSince(Guild, Y, T0), Is.False);
    }

    [Test]
    public void NewEntryAfterBaselineIsModeration()
    {
        var ledger = Baselined();
        ledger.Observe(Guild, [E(100, 99, 1), E(1, X, 1)], T0.AddMinutes(1));
        Assert.That(ledger.WasModeratedSince(Guild, X, T0.AddMinutes(1)), Is.True);
        Assert.That(ledger.WasModeratedSince(Guild, 99, T0.AddMinutes(1)), Is.False);
    }

    [Test]
    public void UnchangedEntryIsNotModeration()
    {
        var ledger = Baselined();
        ledger.Observe(Guild, [E(100, 99, 1)], T0.AddMinutes(1));
        Assert.That(ledger.WasModeratedSince(Guild, 99, T0.AddMinutes(1)), Is.False);
    }

    [Test]
    public void ModeratorRapidDeletesAreNeverSelfDeletes()
    {
        var ledger = Baselined();
        // the moderator deletes 4 messages of X, the entry count grows across fetches
        for (var i = 1; i <= 4; i++)
        {
            var now = T0.AddMinutes(i);
            ledger.Observe(Guild, [E(1, X, i)], now);
            Assert.That(ledger.WasModeratedSince(Guild, X, now), Is.True, $"fetch {i}");
        }
    }

    [Test]
    public void AnotherHandlerObservingFirstDoesNotHideTheChangeForX()
    {
        var ledger = Baselined();
        // first handler (for user Y) observes the change of X's entry
        ledger.Observe(Guild, [E(1, X, 2), E(2, Y, 1)], T0.AddMinutes(1));
        // the later handler for X sees the entry unchanged, but the change is remembered
        ledger.Observe(Guild, [E(1, X, 2), E(2, Y, 1)], T0.AddMinutes(2));
        Assert.That(ledger.WasModeratedSince(Guild, X, T0), Is.True);
        Assert.That(ledger.WasModeratedSince(Guild, Y, T0), Is.True);
    }

    [Test]
    public void ReverseOrderAlsoRemembersBothTargets()
    {
        var ledger = Baselined();
        ledger.Observe(Guild, [E(2, Y, 1)], T0.AddMinutes(1));
        ledger.Observe(Guild, [E(2, Y, 1), E(1, X, 1)], T0.AddMinutes(2));
        Assert.That(ledger.WasModeratedSince(Guild, X, T0), Is.True);
        Assert.That(ledger.WasModeratedSince(Guild, Y, T0), Is.True);
    }

    [Test]
    public void OldModerationDoesNotMatchLaterSince()
    {
        var ledger = Baselined();
        ledger.Observe(Guild, [E(1, X, 1)], T0.AddMinutes(1));
        Assert.That(ledger.WasModeratedSince(Guild, X, T0.AddMinutes(2)), Is.False);
    }

    [Test]
    public void TimestampsOutliveTheBanRecheckWindowThenArePruned()
    {
        var ledger = Baselined();
        ledger.Observe(Guild, [E(1, X, 1)], T0.AddMinutes(1));
        // The ban recheck looks back up to CountWindow + DeleteWindow + DecisionDelay (~72 min).
        ledger.Observe(Guild, [E(1, X, 1)], T0.AddMinutes(75));
        Assert.That(ledger.WasModeratedSince(Guild, X, T0), Is.True);
        ledger.Observe(Guild, [E(1, X, 1)], T0.AddMinutes(123));
        Assert.That(ledger.WasModeratedSince(Guild, X, T0), Is.False);
    }

    [Test]
    public void StaleBaselineEntriesArePrunedAndCountAsNewWhenTheyReturn()
    {
        var ledger = Baselined();
        ledger.Observe(Guild, [E(1, X, 1)], T0.AddMinutes(1));
        ledger.Observe(Guild, [], T0.AddHours(3));
        ledger.Observe(Guild, [E(1, X, 1)], T0.AddHours(3).AddMinutes(1));
        Assert.That(ledger.WasModeratedSince(Guild, X, T0.AddHours(3)), Is.True);
    }

    [Test]
    public void GuildsAreIndependent()
    {
        var ledger = Baselined();
        ledger.Observe(Guild, [E(1, X, 1)], T0.AddMinutes(1));
        Assert.That(ledger.WasModeratedSince(2, X, T0), Is.False);
    }

    [Test]
    public void EntryWithoutTargetIsSkipped()
    {
        Assert.That(DeleteAuditEntry.Create(1, null, 1), Is.Null);
        Assert.That(DeleteAuditEntry.Create(1, X, 3), Is.EqualTo(new DeleteAuditEntry(1, X, 3)));
    }
}
