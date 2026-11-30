using System.Numerics;

namespace Coflnet.DiscordBot.Moderation;

/// <summary>Backend of the moderation message retention, swappable.</summary>
public interface IRetainedMessageStore
{
    /// <summary>False until a valid key is configured and the table exists; nothing is stored before.</summary>
    bool IsEnabled { get; }
    /// <summary>Prepares the backend in the background, returns when ready or cancelled. Never throws.</summary>
    Task InitializeAsync(CancellationToken cancellationToken);
    Task SaveAsync(RetainedMessage message);
    Task<RetainedHistory> GetBeforeAsync(ulong channelId, ulong beforeId, int count, DateTimeOffset now, long? afterVersion = null);
}

public class DisabledRetainedMessageStore : IRetainedMessageStore
{
    public bool IsEnabled => false;
    public Task InitializeAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task SaveAsync(RetainedMessage message) => Task.CompletedTask;
    public Task<RetainedHistory> GetBeforeAsync(ulong channelId, ulong beforeId, int count, DateTimeOffset now, long? afterVersion = null) =>
        Task.FromResult(new RetainedHistory([], 0));
}

public class RetainedMessageStore : IRetainedMessageStore, IRetainedRowSource
{
    public const string TableName = "retained_messages";
    public const string ConfigKey = "MESSAGE_RETENTION:ENCRYPTION_KEY";

    // Pure inserts that expire as a whole: time windows drop whole sstables once everything in them
    // is expired. No deletes ever happen, so a short gc_grace_seconds is safe. Versions of one message
    // are adjacent and ascending: 0 is the message as delivered, later ones the receive time in unix ms.
    public static readonly string CreateTableStatement = $@"CREATE TABLE IF NOT EXISTS {TableName} (
    channel_id varint,
    day int,
    message_id varint,
    version bigint,
    payload blob,
    PRIMARY KEY ((channel_id, day), message_id, version)
) WITH CLUSTERING ORDER BY (message_id DESC, version ASC)
AND default_time_to_live = {RetentionWindow.Seconds}
AND gc_grace_seconds = 10800
AND compaction = {{'class': 'TimeWindowCompactionStrategy', 'compaction_window_unit': 'HOURS', 'compaction_window_size': 6}}";

    public const string InsertStatement =
        $"INSERT INTO {TableName} (channel_id, day, message_id, version, payload) VALUES (?, ?, ?, ?, ?) USING TTL ?";

    public const string NextMessageStatement =
        $"SELECT message_id FROM {TableName} WHERE channel_id = ? AND day = ? AND message_id < ? AND message_id >= ? LIMIT 1";

    public const string OldestStatement =
        $"SELECT message_id, version, payload FROM {TableName} WHERE channel_id = ? AND day = ? AND message_id = ? AND version > ? LIMIT ?";

    // exact reverse of the clustering order (message_id DESC, version ASC), message_id is fixed by the equality
    public const string NewestStatement =
        $"SELECT message_id, version, payload FROM {TableName} WHERE channel_id = ? AND day = ? AND message_id = ? ORDER BY message_id ASC, version DESC LIMIT ?";

    private readonly global::Cassandra.ISession session;
    private readonly RetainedMessageProtector protector;
    private readonly ILogger<RetainedMessageStore> logger;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private volatile bool ready;

    public bool IsEnabled => ready;

    public RetainedMessageStore(global::Cassandra.ISession session, RetentionCrypto crypto, ILogger<RetainedMessageStore> logger,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        this.session = session;
        this.logger = logger;
        this.delay = delay ?? Task.Delay;
        protector = new RetainedMessageProtector(crypto);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        ready = await TableRetry.RunAsync(() => session.ExecuteAsync(new global::Cassandra.SimpleStatement(CreateTableStatement)),
            delay, cancellationToken,
            (error, attempt) => logger.LogError(error, "Could not create table {table} (attempt {attempt}), retrying", TableName, attempt));
    }

    /// <summary>Insert only, edits and deletes in Discord never touch stored rows. Every version expires 48 hours after the message was written.</summary>
    public Task SaveAsync(RetainedMessage message) => SaveAsync(message, DateTimeOffset.UtcNow);

    public Task SaveAsync(RetainedMessage message, DateTimeOffset now)
    {
        var ttl = RetentionWindow.RemainingSeconds(message.MessageId, now);
        if (!ready || ttl <= 0)
            return Task.CompletedTask;
        return session.ExecuteAsync(new global::Cassandra.SimpleStatement(InsertStatement,
            new BigInteger(message.ChannelId), message.Day, new BigInteger(message.MessageId), message.Version,
            protector.Protect(message), ttl));
    }

    public Task<RetainedHistory> GetBeforeAsync(ulong channelId, ulong beforeId, int count, DateTimeOffset now, long? afterVersion = null) =>
        RetainedHistoryReader.ReadAsync(this, protector, channelId, beforeId, count, now, afterVersion);

    public async Task<ulong?> NextMessageIdAsync(ulong channelId, int day, ulong below, ulong cutoff)
    {
        var rows = await session.ExecuteAsync(new global::Cassandra.SimpleStatement(NextMessageStatement,
            new BigInteger(channelId), day, new BigInteger(below), new BigInteger(cutoff)));
        var row = rows.FirstOrDefault();
        return row == null ? null : (ulong)row.GetValue<BigInteger>("message_id");
    }

    public async Task<List<RetainedRow>> OldestAsync(ulong channelId, int day, ulong messageId, long afterVersion, int limit) =>
        ToRows(await session.ExecuteAsync(new global::Cassandra.SimpleStatement(OldestStatement,
            new BigInteger(channelId), day, new BigInteger(messageId), afterVersion, limit)));

    public async Task<List<RetainedRow>> NewestAsync(ulong channelId, int day, ulong messageId, int limit) =>
        ToRows(await session.ExecuteAsync(new global::Cassandra.SimpleStatement(NewestStatement,
            new BigInteger(channelId), day, new BigInteger(messageId), limit)));

    private static List<RetainedRow> ToRows(global::Cassandra.RowSet rows) => rows.Select(r => new RetainedRow
    {
        MessageId = r.GetValue<BigInteger>("message_id"),
        Version = r.GetValue<long>("version"),
        Payload = r.GetValue<byte[]>("payload"),
    }).ToList();
}

/// <summary>Retries an operation with growing pauses until it succeeds or is cancelled.</summary>
public static class TableRetry
{
    public static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(300, 5 * Math.Pow(2, Math.Min(attempt - 1, 10))));

    /// <returns>True when the operation succeeded, false when cancelled first.</returns>
    public static async Task<bool> RunAsync(Func<Task> operation, Func<TimeSpan, CancellationToken, Task> delay,
        CancellationToken cancellationToken, Action<Exception, int> onFailure)
    {
        for (var attempt = 1; !cancellationToken.IsCancellationRequested; attempt++)
        {
            try
            {
                await operation();
                return true;
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                onFailure(error, attempt);
            }
            catch (Exception) { return false; }
            if (!await Pause(delay, Backoff(attempt), cancellationToken))
                return false;
        }
        return false;
    }

    private static async Task<bool> Pause(Func<TimeSpan, CancellationToken, Task> delay, TimeSpan time, CancellationToken cancellationToken)
    {
        try
        {
            await delay(time, cancellationToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}

/// <summary>Creates the table off the startup path so a slow or failing database never blocks the bot.</summary>
public sealed class RetentionInitializer(IRetainedMessageStore store) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await store.InitializeAsync(stoppingToken);
    }
}
