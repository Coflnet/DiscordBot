namespace Coflnet.Discord;

/// <summary>
/// A link message (or a "check DM" ping message, see <c>IsCheckDmScam</c>) that was posted and may get deleted by its author.
/// </summary>
public sealed record TrackedPost(ulong GuildId, ulong ChannelId, ulong MessageId, ulong AuthorId, DateTimeOffset PostedAt, IReadOnlySet<string> Links, bool IsCheckDmScam = false);

/// <summary>
/// Tracks link posts and counts how often a user deletes their own link messages shortly after posting
/// (scammers hide their tracks that way). Pure logic, time is injected, memory is bounded.
/// </summary>
public sealed class SelfDeletedLinkTracker
{
    public static readonly TimeSpan DeleteWindow = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan CountWindow = TimeSpan.FromHours(1);
    public static readonly TimeSpan RepostWindow = TimeSpan.FromMinutes(2);
    public const int BanThreshold = 3;
    internal const int DefaultMaxTrackedPosts = 10_000;

    private readonly object sync = new();
    private readonly int maxPosts;
    // insertion ordered by posting time so the oldest are pruned from the front
    private readonly LinkedList<TrackedPost> order = new();
    private readonly Dictionary<ulong, LinkedListNode<TrackedPost>> posts = new();
    private readonly Dictionary<ulong, DateTimeOffset> forgotten = new();
    private readonly Queue<(ulong MessageId, DateTimeOffset At)> forgottenOrder = new();
    private readonly Dictionary<(ulong GuildId, ulong AuthorId), List<DateTimeOffset>> deletes = new();
    private readonly Dictionary<(ulong GuildId, ulong AuthorId), List<TrackedPost>> recentPosts = new();

    public SelfDeletedLinkTracker(int maxTrackedPosts = DefaultMaxTrackedPosts) => maxPosts = maxTrackedPosts;

    internal int TrackedPostCount { get { lock (sync) return posts.Count; } }

    /// <summary>Tracks a post. An edit of an already tracked post only updates its links.</summary>
    public void RecordLinkPost(ulong guildId, ulong channelId, ulong messageId, ulong authorId, DateTimeOffset postedAt, IEnumerable<string> links, bool isCheckDmScam = false)
    {
        lock (sync)
        {
            var post = new TrackedPost(guildId, channelId, messageId, authorId, postedAt, links.ToHashSet(), isCheckDmScam);
            if (forgotten.ContainsKey(messageId))
                return;
            if (posts.TryGetValue(messageId, out var existing))
                existing.Value = post with { PostedAt = existing.Value.PostedAt };
            else
                posts[messageId] = order.AddLast(post);
            // a link-less ping message would look like a typo fix of a link post
            if (!isCheckDmScam)
                LogRecentPost(post);
            PrunePosts(postedAt);
        }
    }

    /// <summary>
    /// An edit removed the check-DM text or ping (and left no link): a tracked check-DM post is no longer
    /// suspicious and is dropped, so deleting it afterwards cannot ban.
    /// </summary>
    public void ClearCheckDmFlag(ulong messageId)
    {
        lock (sync)
        {
            if (posts.TryGetValue(messageId, out var node) && node.Value.IsCheckDmScam)
                RemovePost(messageId);
        }
    }

    /// <summary>Removes the post and returns it only when it was deleted within <see cref="DeleteWindow"/>.</summary>
    public bool TryTakePost(ulong messageId, DateTimeOffset now, out TrackedPost post)
    {
        lock (sync)
        {
            post = null!;
            if (!posts.TryGetValue(messageId, out var node))
                return false;
            RemovePost(messageId);
            if (now - node.Value.PostedAt > DeleteWindow)
                return false;
            post = node.Value;
            return true;
        }
    }

    /// <summary>The bot deletes the message itself: it must never count and later edits must not track it again.</summary>
    public void Forget(ulong messageId, DateTimeOffset now)
    {
        lock (sync)
        {
            RemovePost(messageId);
            forgotten[messageId] = now;
            forgottenOrder.Enqueue((messageId, now));
            PruneForgotten(now);
        }
    }

    /// <summary>
    /// A post in the same channel within <see cref="RepostWindow"/> before or after the delete, with other links,
    /// is a typo fix (people post the corrected link first or afterwards). Reposting the same links is what scammers do and does not qualify.
    /// </summary>
    public bool IsTypoRepost(TrackedPost deleted, DateTimeOffset deletedAt)
    {
        lock (sync)
        {
            if (!recentPosts.TryGetValue((deleted.GuildId, deleted.AuthorId), out var log))
                return false;
            return log.Any(p => p.MessageId != deleted.MessageId && p.ChannelId == deleted.ChannelId
                && (p.PostedAt - deletedAt).Duration() <= RepostWindow
                && !p.Links.SetEquals(deleted.Links));
        }
    }

    /// <returns>Self-deletes of the user within <see cref="CountWindow"/>, including this one.</returns>
    public int RecordSelfDelete(ulong guildId, ulong authorId, DateTimeOffset now)
    {
        lock (sync)
        {
            PruneDeletes(now);
            var key = (guildId, authorId);
            if (!deletes.TryGetValue(key, out var times))
                deletes[key] = times = new List<DateTimeOffset>();
            times.Add(now);
            return times.Count;
        }
    }

    /// <summary>When the oldest still counted self-delete of the user happened.</summary>
    public DateTimeOffset? FirstSelfDeleteAt(ulong guildId, ulong authorId)
    {
        lock (sync)
            return deletes.TryGetValue((guildId, authorId), out var times) && times.Count > 0 ? times.Min() : null;
    }

    public void ClearUser(ulong guildId, ulong authorId)
    {
        lock (sync)
            deletes.Remove((guildId, authorId));
    }

    private void LogRecentPost(TrackedPost post)
    {
        var key = (post.GuildId, post.AuthorId);
        if (!recentPosts.TryGetValue(key, out var log))
            recentPosts[key] = log = new List<TrackedPost>();
        log.RemoveAll(p => p.MessageId == post.MessageId || post.PostedAt - p.PostedAt > DeleteWindow);
        log.Add(post);
    }

    private void RemovePost(ulong messageId)
    {
        if (!posts.Remove(messageId, out var node))
            return;
        order.Remove(node);
    }

    private void PrunePosts(DateTimeOffset now)
    {
        while (order.First is { } first && (now - first.Value.PostedAt > DeleteWindow || posts.Count > maxPosts))
            RemovePost(first.Value.MessageId);
        PruneRecentPosts(now);
    }

    private void PruneRecentPosts(DateTimeOffset now)
    {
        foreach (var key in recentPosts.Keys.ToList())
        {
            recentPosts[key].RemoveAll(p => now - p.PostedAt > DeleteWindow);
            if (recentPosts[key].Count == 0)
                recentPosts.Remove(key);
        }
    }

    private void PruneForgotten(DateTimeOffset now)
    {
        while (forgottenOrder.TryPeek(out var oldest) && (now - oldest.At > DeleteWindow || forgottenOrder.Count > maxPosts))
        {
            forgottenOrder.Dequeue();
            if (forgotten.TryGetValue(oldest.MessageId, out var at) && at == oldest.At)
                forgotten.Remove(oldest.MessageId);
        }
    }

    private void PruneDeletes(DateTimeOffset now)
    {
        foreach (var key in deletes.Keys.ToList())
        {
            deletes[key].RemoveAll(t => now - t > CountWindow);
            if (deletes[key].Count == 0)
                deletes.Remove(key);
        }
    }
}
