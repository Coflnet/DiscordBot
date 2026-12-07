namespace Coflnet.Discord;

/// <summary>A MESSAGE_DELETE audit log entry: someone deleted messages of <see cref="TargetUserId"/>.</summary>
public sealed record DeleteAuditEntry(ulong Id, ulong TargetUserId, int Count)
{
    /// <summary>Entries of deleted users have no target and cannot be attributed.</summary>
    public static DeleteAuditEntry? Create(ulong id, ulong? targetUserId, int count)
        => targetUserId is { } target ? new DeleteAuditEntry(id, target, count) : null;
}

/// <summary>
/// Remembers when someone else deleted messages of a user, derived from audit log entries. Discord writes an
/// entry only when another user (or bot) deletes a message and merges repeated deletes into one entry with a
/// higher count, so the increase against the last observed baseline is the number of new moderator deletes.
/// The baseline is shared by all callers: every observation sees all targets, never just the current author.
/// </summary>
public sealed class ModeratorDeleteLedger
{
    public static readonly TimeSpan BaselineRetention = TimeSpan.FromHours(2);
    public static readonly TimeSpan TimestampRetention = TimeSpan.FromHours(2);

    private readonly object sync = new();
    private readonly Dictionary<ulong, Dictionary<ulong, (int Count, DateTimeOffset LastSeen)>> baselines = new();
    private readonly Dictionary<(ulong GuildId, ulong UserId), DateTimeOffset> moderated = new();

    /// <summary>
    /// Records a moderation timestamp for every target whose entries grew. The first observation of a guild has
    /// no baseline (for example after a restart) and counts every present target: a missed scammer beats a false ban.
    /// </summary>
    public void Observe(ulong guildId, IEnumerable<DeleteAuditEntry> entries, DateTimeOffset now)
    {
        lock (sync)
        {
            var hadBaseline = baselines.TryGetValue(guildId, out var baseline);
            baseline ??= baselines[guildId] = new();
            foreach (var entry in entries)
                ObserveEntry(guildId, baseline, hadBaseline, entry, now);
            Prune(baseline, now);
        }
    }

    /// <summary>True when messages of the user were deleted by someone else at or after <paramref name="since"/>.</summary>
    public bool WasModeratedSince(ulong guildId, ulong userId, DateTimeOffset since)
    {
        lock (sync)
            return moderated.TryGetValue((guildId, userId), out var at) && at >= since;
    }

    private void ObserveEntry(ulong guildId, Dictionary<ulong, (int Count, DateTimeOffset LastSeen)> baseline,
        bool hadBaseline, DeleteAuditEntry entry, DateTimeOffset now)
    {
        var previous = hadBaseline && baseline.TryGetValue(entry.Id, out var known) ? known.Count : 0;
        baseline[entry.Id] = (entry.Count, now);
        if (entry.Count - previous > 0 || !hadBaseline)
            moderated[(guildId, entry.TargetUserId)] = now;
    }

    private void Prune(Dictionary<ulong, (int Count, DateTimeOffset LastSeen)> baseline, DateTimeOffset now)
    {
        foreach (var id in baseline.Where(e => now - e.Value.LastSeen > BaselineRetention).Select(e => e.Key).ToList())
            baseline.Remove(id);
        foreach (var key in moderated.Where(e => now - e.Value > TimestampRetention).Select(e => e.Key).ToList())
            moderated.Remove(key);
    }
}
