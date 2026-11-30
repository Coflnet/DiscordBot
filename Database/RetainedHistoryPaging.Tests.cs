using System.Text.Json;
using NUnit.Framework;
using static Coflnet.DiscordBot.Moderation.RetentionTestSupport;

namespace Coflnet.DiscordBot.Moderation;

public class NoNewestSource(IEnumerable<RetainedRow> rows) : SortedRowSource(rows)
{
    public override Task<List<RetainedRow>> NewestAsync(ulong channelId, int day, ulong messageId, int limit) => Task.FromResult(new List<RetainedRow>());
}

/// <summary>Follows the continuation cursor through the command's real parsing, the reader and the formatter.</summary>
public class RetainedHistoryPagingTests
{
    private const ulong Guild = IssueEvidenceService.CoflnetGuildId;
    private const ulong Channel = 1540479250002355000;
    private static readonly RetainedMessageProtector Protector = new(new RetentionCrypto(new byte[32]));
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 1, 0, 0, TimeSpan.Zero);
    private static readonly ulong Id = global::Discord.SnowflakeUtils.ToSnowflake(Now.AddHours(-1));
    private static readonly string Emoji1000 = string.Concat(Enumerable.Repeat("\U0001F600", 1000));

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    private record Followed(List<long> Rows, List<RetainedMessage> Readable, int Pages, int Unreadable, int MaxPageRows);

    private static RetainedRow Row(long version, string content, Action<RetainedMessage>? tweak = null, bool broken = false, ulong? id = null)
    {
        var message = Retained(content, version, id ?? Id);
        tweak?.Invoke(message);
        var payload = Protector.Protect(message);
        if (broken)
            payload[^1] ^= 1;
        return new RetainedRow { MessageId = message.MessageId, Version = version, Day = message.Day, Payload = payload };
    }

    private static List<RetainedRow> Rows(int count, Func<int, string> content, Action<RetainedMessage>? tweak = null, Func<int, bool>? broken = null, ulong? id = null) =>
        Enumerable.Range(0, count).Select(i => Row(i, content(i), tweak, broken?.Invoke(i) ?? false, id)).ToList();

    private static async Task<Followed> Follow(IRetainedRowSource source, int maxFileBytes = MessageHistoryFormatter.MaxFileBytes, ulong? id = null)
    {
        var rows = new List<long>();
        var readable = new List<RetainedMessage>();
        var after = (long?)null;
        var pages = 0;
        var unreadable = 0;
        var maxPage = 0;
        while (pages++ < 1000)
        {
            var request = MessageHistoryCommands.ParseRequest(((id ?? Id) + 1).ToString(), 1, after, Guild, Channel);
            Assert.That(request.Error, Is.Null);
            var history = await RetainedHistoryReader.ReadAsync(source, Protector, Channel, request.Before!.Value, 1, Now, request.AfterVersion);
            var page = MessageHistoryFormatter.FitRun(history.Messages.Single(), "", maxFileBytes);
            rows.AddRange(page.Run!.RowVersions);
            readable.AddRange(page.Versions);
            unreadable += page.Unreadable;
            maxPage = Math.Max(maxPage, page.Run.RowVersions.Count);
            var reply = MessageHistoryFormatter.Format(history, maxFileBytes);
            Assert.That(reply.Chunks, Has.All.Length.LessThanOrEqualTo(MessageHistoryFormatter.MaxReplyLength));
            after = page.Run.NextAfter;
            if (after == null)
                break;
        }
        return new Followed(rows, readable, pages, unreadable, maxPage);
    }

    private static void AssertEveryVersionInOrder(Followed followed, int count) =>
        Assert.That(followed.Rows, Is.EqualTo(Enumerable.Range(0, count).Select(i => (long)i).ToList()));

    [Test]
    public async Task TwoThousandFiveHundredSmallVersionsAreAllReachable()
    {
        var followed = await Follow(new SortedRowSource(Rows(2500, i => $"v{i}")));
        AssertEveryVersionInOrder(followed, 2500);
        Assert.That(followed.Pages, Is.EqualTo(13));
    }

    [Test]
    public async Task LargeEmojiVersionsAreAllReachable()
    {
        var a = await Follow(new SortedRowSource(Rows(700, i => Emoji1000 + i)));
        var b = await Follow(new SortedRowSource(Rows(400, i => Emoji1000 + Emoji1000 + i)));
        AssertEveryVersionInOrder(a, 700);
        AssertEveryVersionInOrder(b, 400);
        Assert.Multiple(() =>
        {
            Assert.That(a.Pages, Is.GreaterThan(1));
            Assert.That(b.Readable.Select(v => v.Content).Distinct().Count(), Is.EqualTo(400));
        });
    }

    [Test]
    public async Task AppSizeVersionsWithALargeEmbedAreAllReachable()
    {
        var embed = new RetainedEmbed("t", string.Concat(Enumerable.Repeat("\U0001F600", 2048)), null, null, null, null, null, null, []);
        var followed = await Follow(new SortedRowSource(Rows(300, i => $"v{i}", m => m.Embeds = [embed])));
        AssertEveryVersionInOrder(followed, 300);
    }

    [Test]
    public async Task ScamTextAtEveryPageBoundaryIsFound()
    {
        var scams = new[] { 100, 199, 200, 201, 399, 400 };
        var followed = await Follow(new SortedRowSource(Rows(450, i => scams.Contains(i) ? $"SCAM{i}" : $"v{i}")));
        AssertEveryVersionInOrder(followed, 450);
        Assert.That(followed.Readable.Where(v => v.Content.StartsWith("SCAM")).Select(v => v.Version), Is.EqualTo(scams.Select(i => (long)i)));
    }

    [Test]
    public async Task OneVersionLargerThanTheByteLimitIsStillReadAlone()
    {
        var rows = Rows(10, i => i == 3 ? new string('x', 3_000_000) : $"v{i}");
        var followed = await Follow(new SortedRowSource(rows), maxFileBytes: 20_000_000);
        AssertEveryVersionInOrder(followed, 10);
        Assert.That(followed.Pages, Is.EqualTo(3), "versions 0-2, then the large one alone... then the rest");
    }

    [Test]
    public async Task UndecryptableRowsAtABoundaryAreCountedAndTheCursorAdvancesPastThem()
    {
        var followed = await Follow(new SortedRowSource(Rows(450, i => $"v{i}", broken: i => i is 199 or 200 or 201)));
        AssertEveryVersionInOrder(followed, 450);
        Assert.That(followed.Unreadable, Is.EqualTo(3));
    }

    [Test]
    public async Task TheByteLimitIsCheckedWhileReading()
    {
        var rows = Enumerable.Range(0, 50).Select(i => new RetainedRow { MessageId = Id, Version = i, Day = RetentionWindow.DayOf(Id), Payload = new byte[300_000] }).ToList();
        var source = new SortedRowSource(rows);
        var (read, more) = await RetainedHistoryReader.ReadRunAsync(source, Channel, RetentionWindow.DayOf(Id), Id, -1);
        Assert.Multiple(() =>
        {
            Assert.That(read, Has.Count.EqualTo(6));
            Assert.That(more, Is.True);
            Assert.That(source.RowsReturned, Is.LessThanOrEqualTo(RetainedHistoryReader.RunPageSize + 1), "one small page was fetched, not the whole message");
        });
    }

    [TestCase(199, false)]
    [TestCase(200, false)]
    [TestCase(201, true)]
    public async Task CompleteIsOnlySaidWhenALookAheadFindsNothing(int versions, bool more)
    {
        var history = await RetainedHistoryReader.ReadAsync(new SortedRowSource(Rows(versions, i => $"v{i}")), Protector, Channel, Id + 1, 1, Now);
        var run = history.Messages.Single().Run!;
        Assert.Multiple(() =>
        {
            Assert.That(run.More, Is.EqualTo(more));
            Assert.That(run.NextAfter, Is.EqualTo(more ? 199L : null));
            Assert.That(MessageHistoryFormatter.Format(history).Chunks.Last(), more ? Does.Contain("More versions follow") : Does.Contain("No further versions follow"));
        });
    }

    [Test]
    public async Task AnEmptyNewestReadNeverThrowsAndNeverSaysComplete()
    {
        var history = await RetainedHistoryReader.ReadAsync(new NoNewestSource(Rows(60, i => $"v{i}")), Protector, Channel, Id + 1, 2, Now);
        var message = history.Messages.Single();
        Assert.Multiple(() =>
        {
            Assert.That(message.HasGap, Is.True);
            Assert.That(message.Versions, Has.Count.EqualTo(RetainedHistoryReader.EdgeVersions));
        });
    }

    [Test]
    public async Task AMessageThatExpiredBetweenPagesStopsInsteadOfMixingMessages()
    {
        var older = global::Discord.SnowflakeUtils.ToSnowflake(Now.AddHours(-2));
        var source = new SortedRowSource(Rows(450, i => $"v{i}").Concat(Rows(3, i => "older", id: older)));
        var first = await RetainedHistoryReader.ReadAsync(source, Protector, Channel, Id + 1, 1, Now);
        source.Remove(Id);
        var next = await RetainedHistoryReader.ReadAsync(source, Protector, Channel, Id + 1, 1, Now, first.Messages.Single().Run!.NextAfter);
        source.Remove(older);
        var none = await RetainedHistoryReader.ReadAsync(source, Protector, Channel, Id + 1, 1, Now, 5);
        Assert.Multiple(() =>
        {
            Assert.That(next.TargetMissing, Is.True, "the next message below must not be shown instead");
            Assert.That(next.Messages, Is.Empty);
            Assert.That(none.TargetMissing, Is.True);
            Assert.That(MessageHistoryFormatter.Format(next).Chunks.Single(), Does.Contain("no longer stored"));
        });
    }

    [Test]
    public async Task ARunTooLargeForTheFileIsShortenedFromItsEndAndStillCoversEveryVersion()
    {
        var followed = await Follow(new SortedRowSource(Rows(120, i => new string('a', 3000) + i)), maxFileBytes: 60_000);
        AssertEveryVersionInOrder(followed, 120);
        Assert.That(followed.MaxPageRows, Is.LessThan(30));
    }

    [Test]
    public async Task SummaryOfTenMessagesGivesEachMessageItsOwnBudget()
    {
        var ids = Enumerable.Range(1, 10).Select(i => global::Discord.SnowflakeUtils.ToSnowflake(Now.AddMinutes(-i))).ToArray();
        var rows = Rows(300, i => new string('f', 20_000) + i, id: ids[0]);
        for (var m = 1; m < 10; m++)
            rows.AddRange(Rows(m == 4 ? 3 : 1, i => $"MIDDLE{m}-{i}", id: ids[m]));
        var history = await RetainedHistoryReader.ReadAsync(new SortedRowSource(rows), Protector, Channel, ulong.MaxValue, 10, Now);
        var reply = MessageHistoryFormatter.Format(history);
        var flood = history.Messages[0];
        Assert.Multiple(() =>
        {
            Assert.That(flood.HasGap, Is.True);
            Assert.That(flood.Versions.Sum(v => v.Content.Length), Is.LessThan(RetainedHistoryReader.SummaryByteBudget));
            Assert.That(flood.Versions[0].Version, Is.EqualTo(0));
            Assert.That(flood.Versions[^1].Version, Is.EqualTo(299));
            Assert.That(history.Messages.Skip(1).Any(m => m.HasGap), Is.False);
            Assert.That(history.Messages[4].Versions, Has.Count.EqualTo(3));
            Assert.That(string.Join("\n", reply.Chunks), Does.Contain("MIDDLE4-1"));
        });
    }

    [Test]
    public async Task TenMessagesOfMaximumRealSizeFitTheFileWithoutOmissions()
    {
        var embeds = Enumerable.Range(0, 10).Select(i => new RetainedEmbed("t" + i, Repeat("\U0001F600", 300), null, null, null, null, null, null,
            Enumerable.Range(0, 5).Select(f => new RetainedField("n", new string('v', 100))).ToList())).ToList();
        var rows = new List<RetainedRow>();
        for (var m = 1; m <= 10; m++)
            rows.AddRange(Rows(60, i => Repeat("\U0001F600", 2000) + i, x => x.Embeds = embeds, id: global::Discord.SnowflakeUtils.ToSnowflake(Now.AddMinutes(-m))));
        var history = await RetainedHistoryReader.ReadAsync(new SortedRowSource(rows), Protector, Channel, ulong.MaxValue, 10, Now);
        var reply = MessageHistoryFormatter.Format(history);
        var file = JsonSerializer.Deserialize<MessageHistoryFormatter.HistoryFile>(reply.File!)!;
        Assert.Multiple(() =>
        {
            Assert.That(file.OmittedRecords, Is.EqualTo(0));
            Assert.That(file.Records, Has.Count.EqualTo(10));
            Assert.That(reply.File!.Length, Is.LessThanOrEqualTo(MessageHistoryFormatter.MaxFileBytes));
        });
    }

    [Test]
    public async Task MeasurePeakAllocationOfTheLargestDetailPage()
    {
        var rows = Rows(300, i => Emoji1000 + Emoji1000 + i);
        var source = new SortedRowSource(rows);
        GC.Collect();
        var before = GC.GetTotalAllocatedBytes(true);
        var history = await RetainedHistoryReader.ReadAsync(source, Protector, Channel, Id + 1, 1, Now);
        var reply = MessageHistoryFormatter.Format(history);
        var allocated = GC.GetTotalAllocatedBytes(true) - before;
        var run = history.Messages.Single().Run!;
        TestContext.Out.WriteLine($"MEASURE rows={run.RowVersions.Count} encryptedBytes={rows.Take(run.RowVersions.Count).Sum(r => r.Payload.Length)} file={reply.File!.Length} allocated={allocated}");
        Assert.That(allocated, Is.LessThan(200_000_000));
    }
}
