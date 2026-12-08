using Coflnet.Discord;
using NUnit.Framework;

public class SelfDeletedLinkTrackerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] A = ["https://a.example"];
    private static readonly string[] B = ["https://b.example"];

    [Test]
    public void DeleteWithinWindowIsTaken()
    {
        var tracker = new SelfDeletedLinkTracker();
        tracker.RecordLinkPost(1, 2, 3, 4, T0, A);
        Assert.That(tracker.TryTakePost(3, T0 + SelfDeletedLinkTracker.DeleteWindow, out var post), Is.True);
        Assert.That(post.AuthorId, Is.EqualTo(4UL));
        Assert.That(tracker.TryTakePost(3, T0, out _), Is.False, "entry is removed once taken");
    }

    [Test]
    public void ExpiredPostIsNotTaken()
    {
        var tracker = new SelfDeletedLinkTracker();
        tracker.RecordLinkPost(1, 2, 3, 4, T0, A);
        Assert.That(tracker.TryTakePost(3, T0 + SelfDeletedLinkTracker.DeleteWindow + TimeSpan.FromSeconds(1), out _), Is.False);
    }

    [Test]
    public void ForgetPreventsCounting()
    {
        var tracker = new SelfDeletedLinkTracker();
        tracker.RecordLinkPost(1, 2, 3, 4, T0, A);
        tracker.Forget(3, T0);
        Assert.That(tracker.TryTakePost(3, T0, out _), Is.False);
    }

    [Test]
    public void UnknownMessageIsNotTaken()
        => Assert.That(new SelfDeletedLinkTracker().TryTakePost(99, T0, out _), Is.False);

    [Test]
    public void CountWindowSlides()
    {
        var tracker = new SelfDeletedLinkTracker();
        Assert.That(tracker.RecordSelfDelete(1, 4, T0), Is.EqualTo(1));
        Assert.That(tracker.RecordSelfDelete(1, 4, T0.AddMinutes(30)), Is.EqualTo(2));
        // first one is more than an hour old now
        Assert.That(tracker.RecordSelfDelete(1, 4, T0.AddMinutes(61)), Is.EqualTo(2));
    }

    [Test]
    public void ThresholdIsReachedAfterThreeDeletes()
    {
        var tracker = new SelfDeletedLinkTracker();
        var counts = Enumerable.Range(0, SelfDeletedLinkTracker.BanThreshold)
            .Select(i => tracker.RecordSelfDelete(1, 4, T0.AddMinutes(i))).ToList();
        Assert.That(counts.Last(), Is.EqualTo(SelfDeletedLinkTracker.BanThreshold));
    }

    [Test]
    public void CountsAreSeparatePerUserAndClearable()
    {
        var tracker = new SelfDeletedLinkTracker();
        tracker.RecordSelfDelete(1, 4, T0);
        Assert.That(tracker.RecordSelfDelete(1, 5, T0), Is.EqualTo(1));
        tracker.ClearUser(1, 4);
        Assert.That(tracker.RecordSelfDelete(1, 4, T0), Is.EqualTo(1));
    }

    [Test]
    public void TrackedPostsAreCappedDroppingTheOldest()
    {
        var tracker = new SelfDeletedLinkTracker(maxTrackedPosts: 3);
        for (ulong id = 1; id <= 5; id++)
            tracker.RecordLinkPost(1, 2, id, 4, T0.AddSeconds((int)id), A);
        Assert.That(tracker.TrackedPostCount, Is.EqualTo(3));
        Assert.That(tracker.TryTakePost(1, T0.AddSeconds(5), out _), Is.False);
        Assert.That(tracker.TryTakePost(5, T0.AddSeconds(5), out _), Is.True);
    }

    [Test]
    public void ExpiredPostsArePrunedOnRecord()
    {
        var tracker = new SelfDeletedLinkTracker();
        tracker.RecordLinkPost(1, 2, 1, 4, T0, A);
        tracker.RecordLinkPost(1, 2, 2, 4, T0.AddHours(1), A);
        Assert.That(tracker.TrackedPostCount, Is.EqualTo(1));
    }

    [Test]
    public void RecordAfterForgetDoesNotTrackAgain()
    {
        var tracker = new SelfDeletedLinkTracker();
        tracker.RecordLinkPost(1, 2, 3, 4, T0, A);
        tracker.Forget(3, T0);
        // embed unfurl update arrives after the bot deleted the message
        tracker.RecordLinkPost(1, 2, 3, 4, T0, A);
        Assert.That(tracker.TryTakePost(3, T0, out _), Is.False);
    }

    [Test]
    public void EditOfTrackedPostOnlyUpdatesLinks()
    {
        var tracker = new SelfDeletedLinkTracker();
        tracker.RecordLinkPost(1, 2, 3, 4, T0, A);
        tracker.RecordLinkPost(1, 2, 3, 4, T0, B);
        Assert.That(tracker.TrackedPostCount, Is.EqualTo(1));
        Assert.That(tracker.TryTakePost(3, T0, out var post), Is.True);
        Assert.That(post.Links, Is.EquivalentTo(B));
    }

    [Test]
    public void RepostWithDifferentLinkIsTypoFix()
    {
        var tracker = new SelfDeletedLinkTracker();
        tracker.RecordLinkPost(1, 2, 3, 4, T0, A);
        tracker.TryTakePost(3, T0.AddSeconds(20), out var deleted);
        tracker.RecordLinkPost(1, 2, 5, 4, T0.AddSeconds(30), B);
        Assert.That(tracker.IsTypoRepost(deleted, T0.AddSeconds(20)), Is.True);
    }

    [Test]
    public void CorrectedLinkPostedBeforeTheDeleteIsTypoFix()
    {
        var tracker = new SelfDeletedLinkTracker();
        tracker.RecordLinkPost(1, 2, 3, 4, T0, A);
        tracker.RecordLinkPost(1, 2, 5, 4, T0.AddSeconds(30), B);
        tracker.TryTakePost(3, T0.AddSeconds(60), out var deleted);
        Assert.That(tracker.IsTypoRepost(deleted, T0.AddSeconds(60)), Is.True);
    }

    [Test]
    public void RepostOfTheSameLinkStillCounts()
    {
        var tracker = new SelfDeletedLinkTracker();
        tracker.RecordLinkPost(1, 2, 3, 4, T0, A);
        tracker.TryTakePost(3, T0.AddSeconds(20), out var deleted);
        tracker.RecordLinkPost(1, 2, 5, 4, T0.AddSeconds(30), A);
        Assert.That(tracker.IsTypoRepost(deleted, T0.AddSeconds(20)), Is.False);
    }

    [Test]
    public void RepostInOtherChannelOrTooLateIsNoTypoFix()
    {
        var tracker = new SelfDeletedLinkTracker();
        tracker.RecordLinkPost(1, 2, 3, 4, T0, A);
        tracker.TryTakePost(3, T0, out var deleted);
        tracker.RecordLinkPost(1, 9, 5, 4, T0.AddSeconds(30), B);
        tracker.RecordLinkPost(1, 2, 6, 4, T0.AddMinutes(3), B);
        Assert.That(tracker.IsTypoRepost(deleted, T0), Is.False);
    }

    [Test]
    public void FirstSelfDeleteAtIsTheOldestCounted()
    {
        var tracker = new SelfDeletedLinkTracker();
        tracker.RecordSelfDelete(1, 4, T0.AddMinutes(5));
        tracker.RecordSelfDelete(1, 4, T0);
        Assert.That(tracker.FirstSelfDeleteAt(1, 4), Is.EqualTo(T0));
        Assert.That(tracker.FirstSelfDeleteAt(1, 5), Is.Null);
    }
}

public class CheckDmSelfDeleteTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static SelfDeletedLinkTracker TrackedCheckDm()
    {
        var tracker = new SelfDeletedLinkTracker();
        tracker.RecordLinkPost(1, 2, 3, 4, T0, [], isCheckDmScam: true);
        return tracker;
    }

    [Test]
    public void CheckDmPostWithoutLinkIsTracked()
    {
        var tracker = TrackedCheckDm();
        Assert.That(tracker.TryTakePost(3, T0.AddMinutes(1), out var post), Is.True);
        Assert.That(post.IsCheckDmScam, Is.True);
    }

    [Test]
    public void DeleteAfterWindowDoesNotBan()
        => Assert.That(TrackedCheckDm().TryTakePost(3, T0 + SelfDeletedLinkTracker.DeleteWindow + TimeSpan.FromSeconds(1), out _), Is.False);

    [Test]
    public void EditThatRemovesCheckDmTextUntracksThePost()
    {
        var tracker = TrackedCheckDm();
        tracker.ClearCheckDmFlag(3);
        Assert.That(tracker.TryTakePost(3, T0.AddMinutes(1), out _), Is.False);
    }

    [Test]
    public void ClearingTheFlagKeepsLinkPosts()
    {
        var tracker = new SelfDeletedLinkTracker();
        tracker.RecordLinkPost(1, 2, 3, 4, T0, ["https://a.example"]);
        tracker.ClearCheckDmFlag(3);
        Assert.That(tracker.TryTakePost(3, T0, out _), Is.True);
    }

    [Test]
    public void EditToLinkOnlyClearsTheFlag()
    {
        var tracker = TrackedCheckDm();
        tracker.RecordLinkPost(1, 2, 3, 4, T0.AddMinutes(1), ["https://a.example"]);
        tracker.TryTakePost(3, T0.AddMinutes(2), out var post);
        Assert.That(post.IsCheckDmScam, Is.False);
    }

    [Test]
    public void BotDeleteDoesNotBan()
    {
        var tracker = TrackedCheckDm();
        tracker.Forget(3, T0);
        Assert.That(tracker.TryTakePost(3, T0, out _), Is.False);
        tracker.RecordLinkPost(1, 2, 3, 4, T0, [], isCheckDmScam: true);
        Assert.That(tracker.TryTakePost(3, T0, out _), Is.False, "an edit must not track a forgotten message again");
    }

    [Test]
    public void CheckDmPostIsNotATypoFix()
    {
        var tracker = new SelfDeletedLinkTracker();
        tracker.RecordLinkPost(1, 2, 3, 4, T0, ["https://a.example"]);
        tracker.RecordLinkPost(1, 2, 5, 4, T0.AddSeconds(30), [], isCheckDmScam: true);
        tracker.TryTakePost(3, T0.AddMinutes(1), out var deleted);
        Assert.That(tracker.IsTypoRepost(deleted, T0.AddMinutes(1)), Is.False);
    }
}
