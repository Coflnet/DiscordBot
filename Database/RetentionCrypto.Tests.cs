using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using static Coflnet.DiscordBot.Moderation.RetentionTestSupport;

namespace Coflnet.DiscordBot.Moderation;

public class RetentionCryptoTests
{
    private static RetentionCrypto Crypto(byte fill = 1) => new(Enumerable.Repeat(fill, 32).ToArray());
    private static readonly byte[] Plain = Encoding.UTF8.GetBytes("MARKER-9f3a pаssword https://еvil.example \U0001F600 ‮");

    [Test]
    public void RoundTripKeepsExactUnicode() =>
        Assert.That(Crypto().Decrypt(5, 6, 0, Crypto().Encrypt(5, 6, 0, Plain)), Is.EqualTo(Plain));

    [Test]
    public void CiphertextHidesPlaintextAndDiffersPerEncryption()
    {
        var first = Crypto().Encrypt(5, 6, 0, Plain);
        var second = Crypto().Encrypt(5, 6, 0, Plain);
        var marker = Encoding.ASCII.GetBytes("MARKER-9f3a");
        Assert.Multiple(() =>
        {
            Assert.That(Plain.AsSpan().IndexOf(marker), Is.GreaterThanOrEqualTo(0), "the marker is in the plaintext");
            Assert.That(first.AsSpan().IndexOf(marker), Is.EqualTo(-1));
            Assert.That(first, Is.Not.EqualTo(second));
        });
    }

    [Test]
    public void WrongKeyChangedBytesOtherRowOrOtherVersionFail()
    {
        var blob = Crypto().Encrypt(5, 6, 0, Plain);
        var tampered = (byte[])blob.Clone();
        tampered[^1] ^= 1;
        Assert.Multiple(() =>
        {
            Assert.That(Crypto(2).Decrypt(5, 6, 0, blob), Is.Null);
            Assert.That(Crypto().Decrypt(5, 6, 0, tampered), Is.Null);
            Assert.That(Crypto().Decrypt(7, 6, 0, blob), Is.Null);
            Assert.That(Crypto().Decrypt(5, 7, 0, blob), Is.Null);
            Assert.That(Crypto().Decrypt(5, 6, 1, blob), Is.Null, "an edit cannot pose as the original");
        });
    }

    [Test]
    public void MalformedBlobsAreRejectedCleanly()
    {
        var blob = Crypto().Encrypt(5, 6, 0, Plain);
        var unknownVersion = (byte[])blob.Clone();
        unknownVersion[0] = 2;
        Assert.Multiple(() =>
        {
            Assert.That(Crypto().Decrypt(5, 6, 0, null), Is.Null);
            Assert.That(Crypto().Decrypt(5, 6, 0, []), Is.Null);
            Assert.That(Crypto().Decrypt(5, 6, 0, blob[..20]), Is.Null);
            Assert.That(Crypto().Decrypt(5, 6, 0, unknownVersion), Is.Null);
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("not base64 !!")]
    [TestCase("AAAA")]
    public void InvalidKeysDisableRetentionWithoutThrowing(string? key)
    {
        RetentionCrypto? crypto = null;
        string reason = "";
        Assert.DoesNotThrow(() => crypto = RetentionCrypto.TryCreate(key, out reason));
        Assert.That(crypto, Is.Null);
        Assert.That(reason, Is.Not.Empty);
    }

    [Test]
    public void ValidKeyIsAccepted() =>
        Assert.That(RetentionCrypto.TryCreate(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), out _), Is.Not.Null);

    [Test]
    public void ProtectorRoundTripsAndSkipsForeignRows()
    {
        var protector = new RetainedMessageProtector(Crypto());
        var message = Retained("MARKER-77c1 pаss", version: 1234);
        message.Embeds = [new("t", null, null, null, null, null, null, null, [])];
        var json = Encoding.UTF8.GetString(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(message));
        var payload = protector.Protect(message);
        var restored = protector.Unprotect(message.ChannelId, message.MessageId, 1234, payload);
        Assert.Multiple(() =>
        {
            Assert.That(json, Does.Contain("MARKER-77c1"), "the marker is in the unencrypted JSON");
            Assert.That(Encoding.UTF8.GetString(payload), Does.Not.Contain("MARKER-77c1"));
            Assert.That(restored!.Content, Is.EqualTo(message.Content));
            Assert.That(restored.Version, Is.EqualTo(1234));
            Assert.That(restored.Embeds.Single().Title, Is.EqualTo("t"));
            Assert.That(new RetainedMessageProtector(Crypto(2)).Unprotect(message.ChannelId, message.MessageId, 1234, payload), Is.Null);
        });
    }
}

/// <summary>Rows sorted and limited like the real statements: message_id DESC, version ASC.</summary>
public class SortedRowSource(IEnumerable<RetainedRow> rows) : IRetainedRowSource
{
    private readonly List<RetainedRow> rows = rows.ToList();
    public int Calls { get; private set; }
    public int RowsReturned { get; private set; }

    public void Remove(ulong messageId) => rows.RemoveAll(r => r.MessageId == messageId);

    public Task<ulong?> NextMessageIdAsync(ulong channelId, int day, ulong below, ulong cutoff)
    {
        Calls++;
        var ids = rows.Where(r => r.Day == day && r.MessageId < below && r.MessageId >= cutoff).Select(r => (ulong)r.MessageId);
        return Task.FromResult(ids.Any() ? ids.Max() : (ulong?)null);
    }

    public virtual Task<List<RetainedRow>> OldestAsync(ulong channelId, int day, ulong messageId, long afterVersion, int limit)
    {
        Calls++;
        var page = Of(day, messageId).Where(r => r.Version > afterVersion).OrderBy(r => r.Version).Take(limit).ToList();
        RowsReturned += page.Count;
        return Task.FromResult(page);
    }

    public virtual Task<List<RetainedRow>> NewestAsync(ulong channelId, int day, ulong messageId, int limit)
    {
        Calls++;
        var page = Of(day, messageId).OrderByDescending(r => r.Version).Take(limit).ToList();
        RowsReturned += page.Count;
        return Task.FromResult(page);
    }

    private IEnumerable<RetainedRow> Of(int day, ulong messageId) => rows.Where(r => r.Day == day && r.MessageId == messageId);
}

public class RetentionStorageTests
{
    private const ulong Channel = 1540479250002355000;
    private static readonly RetainedMessageProtector Protector = new(new RetentionCrypto(new byte[32]));
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 1, 0, 0, TimeSpan.Zero);

    private static ulong IdAt(DateTimeOffset time, int sequence = 0) => global::Discord.SnowflakeUtils.ToSnowflake(time) + (ulong)sequence;

    private static RetainedRow Row(ulong id, long version, string content = "x", bool broken = false)
    {
        var message = Retained(content, version, id);
        var payload = Protector.Protect(message);
        if (broken)
            payload[^1] ^= 1;
        return new RetainedRow { MessageId = id, Version = version, Day = message.Day, Payload = payload };
    }

    private static IEnumerable<RetainedRow> Versions(ulong id, int count, Func<int, string>? content = null) =>
        Enumerable.Range(0, count).Select(i => Row(id, i, content?.Invoke(i) ?? $"v{i}"));

    private static Task<RetainedHistory> Read(IEnumerable<RetainedRow> rows, int count, ulong before = ulong.MaxValue) =>
        RetainedHistoryReader.ReadAsync(new SortedRowSource(rows), Protector, Channel, before, count, Now);

    [Test]
    public async Task EditKeepsTheOriginalAndVersionsAreOrderedAndGrouped()
    {
        var id = IdAt(Now.AddHours(-1));
        var history = await Read([Row(id, 1700000000000, "edited"), Row(id, 0, "original")], 5);
        var versions = history.Messages.Single().Versions;
        Assert.Multiple(() =>
        {
            Assert.That(versions.Select(v => v.Content), Is.EqualTo(new[] { "original", "edited" }));
            Assert.That(versions[0].VersionLabel, Is.EqualTo("original"));
            Assert.That(versions[1].VersionLabel, Is.EqualTo("update (app response)"));
        });
    }

    [Test]
    public async Task ScamInTheLastOf120EditsIsShownWithAGapPointingToTheFullRead()
    {
        var id = IdAt(Now.AddHours(-1));
        var history = await Read(Versions(id, 120, i => i == 119 ? "THE SCAM" : $"v{i}"), 5);
        var message = history.Messages.Single();
        Assert.Multiple(() =>
        {
            Assert.That(message.Versions[^1].Content, Is.EqualTo("THE SCAM"));
            Assert.That(message.HasGap, Is.True);
            Assert.That(message.DetailInput, Is.EqualTo(new HistoryInput((id + 1).ToString(), 1, null)));
            Assert.That(message.Versions, Has.Count.EqualTo(50));
        });
    }

    [TestCase(50, false)]
    [TestCase(51, false)]
    [TestCase(52, true)]
    public async Task OnlyARealGapBetweenFirstAndLastVersionsIsReported(int versions, bool gap)
    {
        var id = IdAt(Now.AddHours(-1));
        var history = await Read(Versions(id, versions), 3);
        Assert.Multiple(() =>
        {
            Assert.That(history.Messages.Single().HasGap, Is.EqualTo(gap));
            Assert.That(history.Messages.Single().Versions.Count, Is.EqualTo(gap ? 50 : versions));
        });
    }

    [Test]
    public async Task AFloodOfEditsNeverHidesAnotherMessage()
    {
        var older = IdAt(Now.AddHours(-3));
        var flooded = IdAt(Now.AddHours(-1));
        var history = await Read(Versions(flooded, 300).Concat(Versions(older, 1, _ => "older")), 2);
        Assert.Multiple(() =>
        {
            Assert.That(history.Messages.Select(m => m.MessageId), Is.EqualTo(new[] { flooded, older }));
            Assert.That(history.Messages[1].Versions.Single().Content, Is.EqualTo("older"));
            Assert.That(history.Messages[1].HasGap, Is.False);
        });
    }

    [Test]
    public async Task OrdinaryMessagesGiveNoWarningAndStopAtTheCount()
    {
        var rows = Enumerable.Range(0, 150).SelectMany(i => Versions(IdAt(Now.AddMinutes(-i - 1)), 1));
        var history = await Read(rows, 5);
        Assert.Multiple(() =>
        {
            Assert.That(history.Messages, Has.Count.EqualTo(5));
            Assert.That(history.Messages.Any(m => m.HasGap || m.Unreadable > 0), Is.False);
            Assert.That(history.Skipped, Is.EqualTo(0));
        });
    }

    [Test]
    public async Task ResultsSpanSeveralDaysNewestFirst()
    {
        var ids = new[] { Now.AddHours(-1), Now.AddHours(-25), Now.AddHours(-26), Now.AddHours(-47) }.Select(t => IdAt(t)).ToArray();
        var history = await Read(ids.SelectMany(i => Versions(i, 1)), 4);
        Assert.That(history.Messages.Select(m => m.MessageId), Is.EqualTo(ids));
        Assert.That(ids.Select(RetentionWindow.DayOf).Distinct().Count(), Is.EqualTo(3));
    }

    [Test]
    public async Task UnreadableMessagesCountAsOneAndUnreadableVersionsArePerMessage()
    {
        var newest = IdAt(Now.AddHours(-1));
        var middle = IdAt(Now.AddHours(-2));
        var oldest = IdAt(Now.AddHours(-3));
        var rows = new[]
        {
            Row(newest, 0), Row(newest, 5, broken: true), Row(newest, 6),
            Row(middle, 0, broken: true), Row(middle, 9, broken: true),
            Row(oldest, 0),
        };
        var history = await Read(rows, 2);
        Assert.Multiple(() =>
        {
            Assert.That(history.Messages.Single().Versions, Has.Count.EqualTo(2));
            Assert.That(history.Messages.Single().Unreadable, Is.EqualTo(1));
            Assert.That(history.Skipped, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task FutureCutoffAndTooOldIdsStayBounded()
    {
        var source = new SortedRowSource(Versions(IdAt(Now.AddHours(-60)), 1));
        var old = await RetainedHistoryReader.ReadAsync(source, Protector, Channel, ulong.MaxValue, 5, Now);
        Assert.Multiple(() =>
        {
            Assert.That(old.Messages, Is.Empty, "outside of 48 hours");
            Assert.That(source.Calls, Is.LessThanOrEqualTo(3));
        });
    }

    [Test]
    public void RemainingTtlShrinksWithTheMessageAgeAndEndsAtZero() =>
        Assert.Multiple(() =>
        {
            Assert.That(RetentionWindow.RemainingSeconds(IdAt(Now), Now), Is.InRange(172799, 172800));
            Assert.That(RetentionWindow.RemainingSeconds(IdAt(Now.AddHours(-47)), Now), Is.InRange(3599, 3600));
            Assert.That(RetentionWindow.RemainingSeconds(IdAt(Now.AddHours(-48)), Now), Is.LessThanOrEqualTo(0));
            Assert.That(RetentionWindow.RemainingSeconds(IdAt(Now.AddHours(5)), Now), Is.EqualTo(172800), "capped for future ids");
        });

    [Test]
    public void VersionClockIsStrictlyIncreasingAndPositive()
    {
        var now = DateTimeOffset.UtcNow;
        var versions = Enumerable.Range(0, 1000).AsParallel().Select(_ => VersionClock.Next(now)).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(versions.Distinct().Count(), Is.EqualTo(1000));
            Assert.That(versions.Min(), Is.GreaterThan(0));
            Assert.That(VersionClock.Next(DateTimeOffset.UnixEpoch), Is.GreaterThan(0));
        });
    }

    [Test]
    public async Task TableCreationRetriesUntilItSucceedsWithoutRealWaiting()
    {
        var attempts = 0;
        var delays = new List<TimeSpan>();
        Task Operation() => ++attempts < 3 ? throw new InvalidOperationException("db down") : Task.CompletedTask;
        var succeeded = await TableRetry.RunAsync(Operation, (time, _) => { delays.Add(time); return Task.CompletedTask; },
            CancellationToken.None, (_, _) => { });
        Assert.Multiple(() =>
        {
            Assert.That(succeeded, Is.True);
            Assert.That(attempts, Is.EqualTo(3));
            Assert.That(delays, Is.EqualTo(new[] { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10) }));
        });
    }

    [Test]
    public async Task TableCreationStopsWhenCancelled()
    {
        using var cts = new CancellationTokenSource();
        var succeeded = await TableRetry.RunAsync(() => throw new InvalidOperationException("down"),
            (_, _) => { cts.Cancel(); return Task.FromCanceled(cts.Token); }, cts.Token, (_, _) => { });
        Assert.That(succeeded, Is.False);
    }

    [Test]
    public void BackoffIsCapped() =>
        Assert.That(TableRetry.Backoff(50), Is.EqualTo(TimeSpan.FromMinutes(5)));

    [Test]
    public async Task DisabledStoreStoresNothingAndReadsEmpty()
    {
        var store = new DisabledRetainedMessageStore();
        await store.SaveAsync(new RetainedMessage());
        var history = await store.GetBeforeAsync(1, 2, 5, DateTimeOffset.UtcNow);
        Assert.Multiple(() =>
        {
            Assert.That(store.IsEnabled, Is.False);
            Assert.That(history.Messages, Is.Empty);
        });
    }

    [Test]
    public void DayWalkCoversThreeDaysAndIgnoresFutureAndOldIds() =>
        Assert.Multiple(() =>
        {
            Assert.That(RetentionWindow.DaysToQuery(IdAt(Now), Now), Has.Count.EqualTo(3));
            Assert.That(RetentionWindow.DaysToQuery(ulong.MaxValue, Now), Has.Count.EqualTo(3));
            Assert.That(RetentionWindow.DaysToQuery(IdAt(Now.AddHours(-49)), Now), Is.Empty);
            Assert.That(RetentionWindow.DaysToQuery(IdAt(Now.AddHours(-20)), Now), Has.Count.EqualTo(2));
        });
}

/// <summary>Records the statements the store sends; no database is involved.</summary>
public class RecordingSession : DispatchProxy
{
    public List<global::Cassandra.SimpleStatement> Statements { get; } = new();

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == "ExecuteAsync" && args![0] is global::Cassandra.SimpleStatement statement)
        {
            Statements.Add(statement);
            return Task.FromResult(new global::Cassandra.RowSet());
        }
        throw new NotSupportedException(method.Name);
    }
}

public class RetainedMessageStoreStatementTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 1, 0, 0, TimeSpan.Zero);

    private static (RetainedMessageStore Store, RecordingSession Session) Create()
    {
        var session = DispatchProxy.Create<global::Cassandra.ISession, RecordingSession>();
        var store = new RetainedMessageStore(session, new RetentionCrypto(new byte[32]),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<RetainedMessageStore>.Instance, (_, _) => Task.CompletedTask);
        return (store, (RecordingSession)(object)session);
    }

    [Test]
    public async Task CreateStatementUsesTheSharedTtlAndKeepsOnlyRoutingColumnsInClear()
    {
        var (store, session) = Create();
        await store.InitializeAsync(CancellationToken.None);
        var cql = session.Statements.Single().QueryString;
        Assert.Multiple(() =>
        {
            Assert.That(store.IsEnabled, Is.True);
            Assert.That(cql, Does.Contain("default_time_to_live = 172800"));
            Assert.That(cql, Does.Contain("payload blob").And.Not.Contain("content").And.Not.Contain("author"));
            Assert.That(cql, Does.Contain("PRIMARY KEY ((channel_id, day), message_id, version)"));
            Assert.That(cql, Does.Contain("CLUSTERING ORDER BY (message_id DESC, version ASC)"));
        });
    }

    [Test]
    public async Task InsertBindsTheKeyColumnsAndTheRemainingTtlOfEveryVersion()
    {
        var (store, session) = Create();
        await store.InitializeAsync(CancellationToken.None);
        var id = global::Discord.SnowflakeUtils.ToSnowflake(Now.AddHours(-47));
        var message = Retained("x", 1234, id);
        await store.SaveAsync(message, Now);
        var insert = session.Statements.Last();
        Assert.Multiple(() =>
        {
            Assert.That(insert.QueryString, Does.Contain("INSERT INTO retained_messages").And.Contain("USING TTL ?"));
            Assert.That(insert.QueryValues[2], Is.EqualTo(new System.Numerics.BigInteger(id)));
            Assert.That(insert.QueryValues[3], Is.EqualTo(1234L));
            Assert.That((int)insert.QueryValues[5], Is.InRange(3599, 3600), "a late delivery of the original gets the remaining time too");
        });
    }

    [Test]
    public async Task ExpiredVersionsAndEarlyInsertsAreNotWritten()
    {
        var (store, session) = Create();
        await store.SaveAsync(Retained("x", 0, global::Discord.SnowflakeUtils.ToSnowflake(Now)), Now);
        await store.InitializeAsync(CancellationToken.None);
        var count = session.Statements.Count;
        await store.SaveAsync(Retained("x", 1234, global::Discord.SnowflakeUtils.ToSnowflake(Now.AddHours(-49))), Now);
        Assert.That(session.Statements, Has.Count.EqualTo(count));
        Assert.That(count, Is.EqualTo(1), "only the CREATE ran, nothing is stored before the table exists");
    }

    [Test]
    public async Task SelectStatementsHaveTheExpectedShapeAndBoundValues()
    {
        var (store, session) = Create();
        await store.NextMessageIdAsync(7, 20000, 99, 50);
        await store.OldestAsync(7, 20000, 99, -1, 26);
        await store.NewestAsync(7, 20000, 99, 25);
        var statements = session.Statements;
        Assert.Multiple(() =>
        {
            Assert.That(statements[0].QueryString, Does.Contain("message_id < ?").And.Contain("message_id >= ?").And.EndWith("LIMIT 1"));
            Assert.That(statements[0].QueryValues, Is.EqualTo(new object[] { new System.Numerics.BigInteger(7), 20000, new System.Numerics.BigInteger(99), new System.Numerics.BigInteger(50) }));
            Assert.That(statements[1].QueryString, Does.Contain("message_id = ?").And.Contain("version > ?").And.EndWith("LIMIT ?"));
            Assert.That(statements[1].QueryValues, Is.EqualTo(new object[] { new System.Numerics.BigInteger(7), 20000, new System.Numerics.BigInteger(99), -1L, 26 }));
            Assert.That(statements[2].QueryString, Does.Contain("ORDER BY message_id ASC, version DESC").And.EndWith("LIMIT ?"));
            Assert.That(statements[2].QueryValues, Is.EqualTo(new object[] { new System.Numerics.BigInteger(7), 20000, new System.Numerics.BigInteger(99), 25 }));
        });
    }
}
