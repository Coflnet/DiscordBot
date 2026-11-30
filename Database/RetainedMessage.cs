using System.Text.Json.Serialization;

namespace Coflnet.DiscordBot.Moderation;

public record RetainedField(string Name, string Value);

public record RetainedEmbed(string? Title, string? Description, string? Url, string? AuthorName, string? AuthorUrl,
    string? FooterText, string? ImageUrl, string? ThumbnailUrl, List<RetainedField> Fields);

/// <summary>Only name and url are kept, attachment files are never downloaded or stored.</summary>
public record RetainedAttachment(string Name, string Url);

/// <summary>A forwarded message: Discord delivers its text, embeds and attachments as a snapshot. The author is usually missing.</summary>
public record RetainedForward(string Content, List<RetainedEmbed> Embeds, List<RetainedAttachment> Attachments,
    List<string> Extras, ulong? AuthorId, string? AuthorUsername);

/// <summary>
/// A user message version kept for moderation, never exposed over HTTP. Everything except the routing
/// ids is serialized and encrypted by <see cref="RetainedMessageProtector"/> before it is stored.
/// </summary>
public class RetainedMessage
{
    public const long OriginalVersion = 0;

    [JsonIgnore] public ulong ChannelId { get; set; }
    [JsonIgnore] public ulong MessageId { get; set; }
    /// <summary>0 is the message as first delivered, every later accepted update gets its own receive time in unix ms (see <see cref="VersionClock"/>).</summary>
    [JsonIgnore] public long Version { get; set; }
    [JsonIgnore] public int Day => RetentionWindow.DayOf(MessageId);
    public ulong GuildId { get; set; }
    public ulong AuthorId { get; set; }
    public string AuthorUsername { get; set; } = string.Empty;
    /// <summary>Stored in full and unmodified, look-alike characters matter.</summary>
    public string Content { get; set; } = string.Empty;
    public List<RetainedEmbed> Embeds { get; set; } = [];
    public List<RetainedAttachment> Attachments { get; set; } = [];
    public List<RetainedForward> Forwarded { get; set; } = [];
    public ulong? ForwardOriginChannelId { get; set; }
    public ulong? ForwardOriginMessageId { get; set; }
    /// <summary>Other visible text: components, poll, stickers. One labelled line each.</summary>
    public List<string> Extras { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Edit time from the Discord payload, if any.</summary>
    public DateTimeOffset? EditedAt { get; set; }
    /// <summary>The message was a loading placeholder of a deferred app response.</summary>
    public bool IsPlaceholder { get; set; }
    /// <summary>User who triggered the interaction that produced this message, 0 if none.</summary>
    public ulong InteractionUserId { get; set; }

    public string VersionLabel
    {
        get
        {
            if (Version == OriginalVersion)
                return IsPlaceholder ? "placeholder for an app response" : "original";
            return EditedAt is { } edited ? $"edited <t:{edited.ToUnixTimeSeconds()}:f>" : "update (app response)";
        }
    }
}

/// <summary>One contiguous page of versions of one message.</summary>
/// <param name="After">Cursor this run started after, -1 for the first version.</param>
/// <param name="RowVersions">Version of every row in the run, readable or not, oldest first.</param>
/// <param name="More">A further row exists after the run.</param>
public record DetailRun(long After, List<long> RowVersions, bool More)
{
    /// <summary>The cursor that continues this run: the last row in it, so unreadable rows are passed too.</summary>
    public long? NextAfter => More && RowVersions.Count > 0 ? RowVersions[^1] : null;
}

/// <summary>The input that shows more versions of one message, option names and values kept apart.</summary>
public record HistoryInput(string Before, int Count, string? AfterVersion);

/// <summary>The stored versions of one message, oldest first.</summary>
/// <param name="Unreadable">Versions that could not be decrypted.</param>
/// <param name="HasGap">Summary mode: versions in between were not read or did not fit the byte budget.</param>
/// <param name="Run">Detail mode only.</param>
public record RetainedMessageVersions(ulong MessageId, List<RetainedMessage> Versions, int Unreadable = 0, bool HasGap = false, DetailRun? Run = null)
{
    /// <summary>Detail input for this message; the cursor is set when a detail run has more.</summary>
    public HistoryInput DetailInput => new((MessageId + 1).ToString(), 1, Run?.NextAfter?.ToString());

    /// <summary>The first <paramref name="rows"/> rows of a run, with the cursor moved back to the last of them.</summary>
    public RetainedMessageVersions Truncate(int rows)
    {
        var run = Run!;
        if (rows >= run.RowVersions.Count)
            return this;
        var kept = run.RowVersions.Take(rows).ToList();
        var versions = Versions.Where(v => v.Version <= kept[^1]).ToList();
        return this with { Versions = versions, Unreadable = kept.Count - versions.Count, Run = run with { RowVersions = kept, More = true } };
    }
}

/// <param name="Skipped">Messages (not versions) with no readable version.</param>
/// <param name="TargetMissing">A continuation asked for a message that is no longer stored.</param>
public record RetainedHistory(List<RetainedMessageVersions> Messages, int Skipped, bool TargetMissing = false);

/// <summary>Strictly increasing receive time in unix ms, so every accepted update gets its own version.</summary>
public static class VersionClock
{
    private static long last;

    public static long Next(DateTimeOffset now)
    {
        var wanted = Math.Max(1, now.ToUnixTimeMilliseconds());
        while (true)
        {
            var seen = Volatile.Read(ref last);
            var next = Math.Max(wanted, seen + 1);
            if (Interlocked.CompareExchange(ref last, next, seen) == seen)
                return next;
        }
    }
}
