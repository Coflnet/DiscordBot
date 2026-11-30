using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Coflnet.DiscordBot.Moderation;

/// <param name="Chunks">Reply texts that each fit into one Discord message.</param>
/// <param name="File">The complete unmodified result as JSON, set when anything was shortened or is not shown in full.</param>
public record MessageHistoryReply(IReadOnlyList<string> Chunks, byte[]? File);

/// <summary>Builds the moderator reply; stored content is shown inside a code block so links are inert.</summary>
public static class MessageHistoryFormatter
{
    public const int MaxReplyLength = 2000;
    public const string FileName = "message-history.json";
    /// <summary>Stays below the smallest upload limit of a guild.</summary>
    public const int MaxFileBytes = 8 * 1024 * 1024;
    internal const int MaxContentLength = 300;
    internal const int MaxAttachmentNameLength = 50;
    internal const int MaxAttachmentsShown = 5;
    internal const int MaxUsernameLength = 40;
    internal const int MaxVersionsShown = 3;

    private const string Notice = "Only messages from the last 48 hours since this feature was deployed are stored.";

    // Relaxed so look-alike characters stay readable in the file, it is never rendered as HTML.
    private static readonly JsonSerializerOptions FileOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string NotConfigured =>
        "Message retention is not configured or unavailable, so no messages are stored.";

    public static string TargetGone =>
        "That message is no longer stored (it expired), so its next page cannot be read.";

    public static MessageHistoryReply Format(RetainedHistory history, int maxFileBytes = MaxFileBytes)
    {
        if (history.TargetMissing)
            return new([TargetGone], null);
        var header = HistoryHeader(history);
        if (history.Messages.Count == 0)
            return new([$"No stored messages found before that point in this channel. {header}"], null);
        var prepared = history with { Messages = history.Messages.Select(m => FitRun(m, header, maxFileBytes)).ToList() };
        var units = BuildUnits(prepared, prepared.Messages.Count, out var shortened);
        var needsFile = shortened || prepared.Messages.Any(NeedsFile);
        var file = needsFile ? BuildFile(prepared, header, maxFileBytes) : null;
        if (file != null && file.KeptRecords < prepared.Messages.Count)
            units = BuildUnits(prepared, file.KeptRecords, out _);
        var intro = $"Messages before that point, newest first. {header}{OmissionNote(file, prepared)}";
        return new(Pack([intro, .. units]), file?.Bytes);
    }

    private static bool NeedsFile(RetainedMessageVersions message) =>
        message.HasGap || message.Run?.More == true || message.Versions.Any(v => v.Attachments.Count > 0);

    private static string OmissionNote(FileResult? file, RetainedHistory history) =>
        file == null || file.KeptRecords == history.Messages.Count
            ? ""
            : $" The file omits {history.Messages.Count - file.KeptRecords} message(s) to fit the upload limit.";

    private static string HistoryHeader(RetainedHistory history)
    {
        var skipped = history.Skipped == 0 ? "" : $" {history.Skipped} stored message(s) could not be read and were skipped.";
        return Notice + skipped;
    }

    /// <summary>Detail pages are shortened from their end until the file fits, the cursor moves back with them.</summary>
    internal static RetainedMessageVersions FitRun(RetainedMessageVersions message, string header, int maxBytes)
    {
        if (message.Run == null || FileFits(message, header, maxBytes))
            return message;
        int low = 1, high = message.Run.RowVersions.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (FileFits(message.Truncate(middle), header, maxBytes))
                low = middle;
            else
                high = middle - 1;
        }
        return message.Truncate(low);
    }

    private static bool FileFits(RetainedMessageVersions message, string header, int maxBytes) =>
        Serialize(new RetainedHistory([message], 0), header, [ToRecord(message)]).Length <= maxBytes;

    private static List<string> BuildUnits(RetainedHistory history, int keptRecords, out bool shortened)
    {
        shortened = false;
        var units = new List<string>();
        for (var i = 0; i < history.Messages.Count; i++)
            units.AddRange(FormatMessage(history.Messages[i], i < keptRecords, ref shortened));
        return units;
    }

    internal static List<string> FormatMessage(RetainedMessageVersions message, bool inFile, ref bool shortened)
    {
        var units = new List<string>();
        if (message.Versions.Count == 0)
            units.Add($"Message `{message.MessageId}`: no version could be read.");
        else
            units.Add(Header(message.Versions[0], ref shortened));
        var shown = message.Versions.Count <= MaxVersionsShown
            ? message.Versions
            : [message.Versions[0], message.Versions[^1]];
        foreach (var version in shown)
            units.Add(FormatVersion(version, ref shortened));
        shortened |= message.Versions.Count > shown.Count;
        var note = MessageNote(message, message.Versions.Count - shown.Count, inFile);
        if (note.Length > 0)
            units.Add(note);
        return units;
    }

    private static string MessageNote(RetainedMessageVersions message, int hidden, bool inFile)
    {
        var notes = new List<string>();
        if (hidden > 0)
            notes.Add(inFile ? $"{hidden} more version(s) are in the file." : $"{hidden} more version(s) are not shown and the file has no room for this message.");
        if (message.Unreadable > 0)
            notes.Add($"{message.Unreadable} version(s) could not be read.");
        if (message.HasGap)
            notes.Add($"Some versions of this message were not read. {Describe(message.DetailInput)}");
        if (message.Run is { More: true })
            notes.Add($"More versions follow. {Describe(message.DetailInput)}");
        else if (message.Run != null)
            notes.Add("No further versions follow.");
        return string.Join(' ', notes);
    }

    /// <summary>Option names and values apart, so nothing here can be pasted into one option.</summary>
    internal static string Describe(HistoryInput input)
    {
        var after = input.AfterVersion == null ? "" : $", option `after-version` = `{input.AfterVersion}`";
        return $"Run `/{MessageHistoryCommands.CommandName}` with option `before` = `{input.Before}`, option `count` = `{input.Count}`{after}.";
    }

    private static string Header(RetainedMessage message, ref bool shortened)
    {
        var text = new StringBuilder();
        text.Append($"<@{message.AuthorId}> `{Inline(message.AuthorUsername, MaxUsernameLength, ref shortened)}` id `{message.AuthorId}`");
        text.Append($" <t:{message.CreatedAt.ToUnixTimeSeconds()}:f> message `{message.MessageId}`");
        if (message.InteractionUserId != 0)
            text.Append($"\nsent by an app on behalf of <@{message.InteractionUserId}> id `{message.InteractionUserId}`");
        return text.ToString();
    }

    internal static string FormatVersion(RetainedMessage message, ref bool shortened)
    {
        var text = new StringBuilder($"**{message.VersionLabel}**\n");
        text.Append($"```\n{CodeBlockContent(BodyText(message), ref shortened)}\n```");
        text.Append(FormatAttachments(message.Attachments, ref shortened));
        return text.ToString();
    }

    /// <summary>Text, embeds, forwards and other visible text exactly as stored, for the reply and the file.</summary>
    internal static string BodyText(RetainedMessage message)
    {
        var lines = new List<string>();
        if (message.Content.Length > 0)
            lines.Add(message.Content);
        foreach (var embed in message.Embeds)
            AddEmbed(lines, "[embed]", embed);
        lines.AddRange(message.Extras);
        if (message.ForwardOriginMessageId != null)
            lines.Add($"[forward origin] channel {message.ForwardOriginChannelId} message {message.ForwardOriginMessageId}");
        foreach (var forward in message.Forwarded)
            AddForward(lines, forward);
        return string.Join('\n', lines);
    }

    private static void AddForward(List<string> lines, RetainedForward forward)
    {
        var author = forward.AuthorId == null ? "" : $" (author {forward.AuthorUsername} {forward.AuthorId})";
        lines.Add($"[forwarded]{author} {forward.Content}");
        foreach (var embed in forward.Embeds)
            AddEmbed(lines, "[forwarded embed]", embed);
        lines.AddRange(forward.Extras.Select(e => "[forwarded] " + e));
        lines.AddRange(forward.Attachments.Select(a => $"[forwarded attachment] {a.Name} {a.Url}"));
    }

    private static void AddEmbed(List<string> lines, string prefix, RetainedEmbed embed)
    {
        AddIfSet(lines, $"{prefix} title: ", embed.Title);
        AddIfSet(lines, $"{prefix} description: ", embed.Description);
        AddIfSet(lines, $"{prefix} url: ", embed.Url);
        AddIfSet(lines, $"{prefix} author: ", embed.AuthorName);
        AddIfSet(lines, $"{prefix} author url: ", embed.AuthorUrl);
        AddIfSet(lines, $"{prefix} footer: ", embed.FooterText);
        AddIfSet(lines, $"{prefix} image: ", embed.ImageUrl);
        AddIfSet(lines, $"{prefix} thumbnail: ", embed.ThumbnailUrl);
        lines.AddRange(embed.Fields.Select(f => $"{prefix} field {f.Name}: {f.Value}"));
    }

    private static void AddIfSet(List<string> lines, string label, string? value)
    {
        if (!string.IsNullOrEmpty(value))
            lines.Add(label + value);
    }

    internal static string CodeBlockContent(string content, ref bool shortened)
    {
        var safe = content.Replace('`', '\'').Replace("\r", "");
        shortened |= safe != content;
        if (safe.Length == 0)
            return "(no text)";
        if (safe.Length <= MaxContentLength)
            return safe;
        shortened = true;
        return Cut(safe, MaxContentLength) + "... (truncated)";
    }

    private static string FormatAttachments(List<RetainedAttachment> attachments, ref bool shortened)
    {
        if (attachments.Count == 0)
            return "";
        var names = new List<string>();
        foreach (var attachment in attachments.Take(MaxAttachmentsShown))
            names.Add($"`{Inline(attachment.Name, MaxAttachmentNameLength, ref shortened)}`");
        var more = attachments.Count > MaxAttachmentsShown ? $" and {attachments.Count - MaxAttachmentsShown} more" : "";
        shortened |= more.Length > 0;
        return $"\nAttachments: {string.Join(", ", names)}{more}";
    }

    private static string Inline(string value, int maxLength, ref bool shortened)
    {
        var safe = value.Replace('`', '\'').Replace('\n', ' ').Replace('\r', ' ');
        shortened |= safe != value;
        if (safe.Length <= maxLength)
            return safe;
        shortened = true;
        return Cut(safe, maxLength) + "...";
    }

    /// <summary>Cuts to at most <paramref name="max"/> chars without splitting a surrogate pair.</summary>
    internal static string Cut(string value, int max)
    {
        if (value.Length <= max)
            return value;
        var end = char.IsHighSurrogate(value[max - 1]) ? max - 1 : max;
        return value[..end];
    }

    private static List<string> Pack(List<string> units)
    {
        var chunks = new List<string>();
        var current = new StringBuilder();
        foreach (var unit in units)
        {
            if (current.Length > 0 && current.Length + 1 + unit.Length > MaxReplyLength)
            {
                chunks.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0)
                current.Append('\n');
            current.Append(unit);
        }
        chunks.Add(current.ToString());
        return chunks;
    }

    public record FileVersion(string Label, long Version, DateTimeOffset CreatedAt, DateTimeOffset? EditedAt, bool IsPlaceholder, string AuthorId,
        string AuthorUsername, string InteractionUserId, string Content, List<RetainedEmbed> Embeds, List<RetainedAttachment> Attachments,
        List<RetainedForward> Forwarded, string? ForwardOriginChannelId, string? ForwardOriginMessageId, List<string> Extras);

    public record FileRecord(string ChannelId, string MessageId, int UnreadableVersions, bool HasGap, bool MoreVersions,
        HistoryInput? ContinueWith, List<FileVersion> Versions);

    public record HistoryFile(string Notice, int SkippedMessages, int OmittedRecords, List<FileRecord> Records);

    internal record FileResult(byte[] Bytes, int KeptRecords);

    /// <summary>
    /// Structured JSON, so message text cannot pose as another record. Versions are never dropped from a record;
    /// only if the whole file is over the limit, whole records go from the end and the reply says so.
    /// </summary>
    internal static FileResult BuildFile(RetainedHistory history, string header, int maxBytes)
    {
        var records = history.Messages.Select(ToRecord).ToList();
        while (true)
        {
            var bytes = Serialize(history, header, records);
            if (bytes.Length <= maxBytes || records.Count == 0)
                return new(bytes, records.Count);
            records.RemoveAt(records.Count - 1);
        }
    }

    private static byte[] Serialize(RetainedHistory history, string header, List<FileRecord> records) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new HistoryFile(header, history.Skipped, history.Messages.Count - records.Count, records), FileOptions);

    private static FileRecord ToRecord(RetainedMessageVersions message) =>
        new(message.Versions.FirstOrDefault()?.ChannelId.ToString() ?? "", message.MessageId.ToString(), message.Unreadable, message.HasGap,
            message.Run?.More == true, message.HasGap || message.Run?.More == true ? message.DetailInput : null,
            message.Versions.Select(ToVersion).ToList());

    private static FileVersion ToVersion(RetainedMessage v) =>
        new(v.VersionLabel, v.Version, v.CreatedAt, v.EditedAt, v.IsPlaceholder, v.AuthorId.ToString(), v.AuthorUsername,
            v.InteractionUserId.ToString(), v.Content, v.Embeds, v.Attachments, v.Forwarded,
            v.ForwardOriginChannelId?.ToString(), v.ForwardOriginMessageId?.ToString(), v.Extras);
}
