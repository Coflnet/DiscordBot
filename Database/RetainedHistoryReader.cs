using System.Numerics;

namespace Coflnet.DiscordBot.Moderation;

public class RetainedRow
{
    public BigInteger ChannelId { get; set; }
    public int Day { get; set; }
    public BigInteger MessageId { get; set; }
    public long Version { get; set; }
    public byte[] Payload { get; set; } = [];
}

/// <summary>The bounded reads the history needs; the store implements them with one CQL statement each.</summary>
public interface IRetainedRowSource
{
    /// <summary>The highest message id in the day partition that is below <paramref name="below"/> and not older than <paramref name="cutoff"/>.</summary>
    Task<ulong?> NextMessageIdAsync(ulong channelId, int day, ulong below, ulong cutoff);
    /// <summary>Versions of one message above <paramref name="afterVersion"/>, oldest first.</summary>
    Task<List<RetainedRow>> OldestAsync(ulong channelId, int day, ulong messageId, long afterVersion, int limit);
    /// <summary>The newest versions of one message, newest first.</summary>
    Task<List<RetainedRow>> NewestAsync(ulong channelId, int day, ulong messageId, int limit);
}

/// <summary>
/// Summary mode (several messages) reads the ends of each message within a byte budget. Detail mode
/// (<c>count</c> 1) reads one contiguous run of a single message that a cursor can continue, so every
/// stored version is reachable.
/// </summary>
public static class RetainedHistoryReader
{
    public const int EdgeVersions = 25;
    public const int SummaryByteBudget = 600 * 1024;
    public const int RunMaxVersions = 200;
    public const int RunMaxBytes = 2 * 1024 * 1024;
    public const int RunPageSize = 10;
    public const long FromFirstVersion = -1;

    public static Task<RetainedHistory> ReadAsync(IRetainedRowSource source, RetainedMessageProtector protector,
        ulong channelId, ulong beforeId, int count, DateTimeOffset now, long? afterVersion = null) =>
        count == 1
            ? ReadDetailAsync(source, protector, channelId, beforeId, now, afterVersion)
            : ReadSummaryAsync(source, protector, channelId, beforeId, count, now);

    private static async Task<RetainedHistory> ReadSummaryAsync(IRetainedRowSource source, RetainedMessageProtector protector,
        ulong channelId, ulong beforeId, int count, DateTimeOffset now)
    {
        var messages = new List<RetainedMessageVersions>();
        var skipped = 0;
        var below = beforeId;
        var cutoff = RetentionWindow.CutoffId(now);
        foreach (var day in RetentionWindow.DaysToQuery(beforeId, now))
        {
            while (messages.Count + skipped < count)
            {
                var id = await source.NextMessageIdAsync(channelId, day, below, cutoff);
                if (id == null)
                    break;
                below = id.Value;
                var (rows, gap) = await ReadEdgesAsync(source, channelId, day, id.Value);
                var message = Decode(protector, channelId, id.Value, rows, gap, null);
                if (message.Versions.Count == 0)
                    skipped++;
                else
                    messages.Add(message);
            }
        }
        return new RetainedHistory(messages, skipped);
    }

    // First and last versions; one extra row and a between-check tell whether the two ends touch.
    private static async Task<(List<RetainedRow>, bool)> ReadEdgesAsync(IRetainedRowSource source, ulong channelId, int day, ulong id)
    {
        var first = await source.OldestAsync(channelId, day, id, FromFirstVersion, EdgeVersions + 1);
        if (first.Count <= EdgeVersions)
            return (first, false);
        var last = await source.NewestAsync(channelId, day, id, EdgeVersions);
        var gap = last.Count == 0 || await HasRowsBetweenAsync(source, channelId, day, id, first[EdgeVersions].Version, last.Min(r => r.Version));
        var rows = Merge(gap ? first.Take(EdgeVersions) : first, last);
        var fitted = FitBudget(rows, SummaryByteBudget);
        return (fitted, gap || fitted.Count < rows.Count);
    }

    private static async Task<bool> HasRowsBetweenAsync(IRetainedRowSource source, ulong channelId, int day, ulong id, long after, long before)
    {
        if (before <= after)
            return false;
        var next = await source.OldestAsync(channelId, day, id, after, 1);
        return next.Count > 0 && next[0].Version < before;
    }

    /// <summary>Keeps the first and last row always, then adds rows from both ends inward while the byte budget allows.</summary>
    internal static List<RetainedRow> FitBudget(List<RetainedRow> rows, int budget)
    {
        if (rows.Sum(r => r.Payload.Length) <= budget || rows.Count <= 2)
            return rows;
        var kept = new SortedDictionary<long, RetainedRow> { [rows[0].Version] = rows[0], [rows[^1].Version] = rows[^1] };
        var used = rows[0].Payload.Length + rows[^1].Payload.Length;
        for (var i = 1; i <= rows.Count / 2; i++)
            foreach (var row in new[] { rows[i], rows[^(i + 1)] })
                used = TryAdd(kept, row, used, budget);
        return kept.Values.ToList();
    }

    private static int TryAdd(SortedDictionary<long, RetainedRow> kept, RetainedRow row, int used, int budget)
    {
        if (kept.ContainsKey(row.Version) || used + row.Payload.Length > budget)
            return used;
        kept[row.Version] = row;
        return used + row.Payload.Length;
    }

    private static async Task<RetainedHistory> ReadDetailAsync(IRetainedRowSource source, RetainedMessageProtector protector,
        ulong channelId, ulong beforeId, DateTimeOffset now, long? afterVersion)
    {
        var cutoff = RetentionWindow.CutoffId(now);
        foreach (var day in RetentionWindow.DaysToQuery(beforeId, now))
        {
            var id = await source.NextMessageIdAsync(channelId, day, beforeId, cutoff);
            if (id == null)
                continue;
            if (afterVersion != null && id != beforeId - 1)
                return new RetainedHistory([], 0, TargetMissing: true);
            var after = afterVersion ?? FromFirstVersion;
            var (rows, more) = await ReadRunAsync(source, channelId, day, id.Value, after);
            var message = Decode(protector, channelId, id.Value, rows, false, new DetailRun(after, rows.Select(r => r.Version).ToList(), more));
            return new RetainedHistory([message], 0);
        }
        return new RetainedHistory([], 0, TargetMissing: afterVersion != null);
    }

    // One contiguous ascending run. The limits are checked row by row while reading, a page is fetched
    // with one extra row that tells whether anything follows. Always at least one version.
    internal static async Task<(List<RetainedRow> Rows, bool More)> ReadRunAsync(IRetainedRowSource source, ulong channelId, int day, ulong id, long after)
    {
        var rows = new List<RetainedRow>();
        var bytes = 0;
        while (true)
        {
            var want = Math.Min(RunPageSize, RunMaxVersions - rows.Count);
            var page = await source.OldestAsync(channelId, day, id, after, want + 1);
            foreach (var row in page.Take(want))
            {
                if (rows.Count > 0 && bytes + row.Payload.Length > RunMaxBytes)
                    return (rows, true);
                rows.Add(row);
                bytes += row.Payload.Length;
            }
            if (page.Count <= want)
                return (rows, false);
            if (rows.Count >= RunMaxVersions)
                return (rows, true);
            after = rows[^1].Version;
        }
    }

    private static RetainedMessageVersions Decode(RetainedMessageProtector protector, ulong channelId, ulong id, List<RetainedRow> rows,
        bool gap, DetailRun? run)
    {
        var versions = rows.Select(r => protector.Unprotect(channelId, id, r.Version, r.Payload)).OfType<RetainedMessage>().ToList();
        return new RetainedMessageVersions(id, versions, rows.Count - versions.Count, gap, run);
    }

    private static List<RetainedRow> Merge(params IEnumerable<RetainedRow>[] parts) =>
        parts.SelectMany(p => p).GroupBy(r => r.Version).Select(g => g.First()).OrderBy(r => r.Version).ToList();
}
