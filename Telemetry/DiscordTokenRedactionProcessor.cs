using System.Diagnostics;
using OpenTelemetry;

namespace Coflnet.DiscordBot.Telemetry;

/// <summary>
/// Rewrites Discord tokens out of the string tags, display name and status description of every finished
/// span (url.full, url.path, http.url, ...) before the exporter sees it. Events (e.g. exception messages)
/// and links are NOT covered, <see cref="ActivityEvent"/> cannot be changed after it was added. Has to sit
/// in front of the export processor in the pipeline, see <see cref="TelemetrySetup.AddBotTracing"/>. Runs
/// on every activity, not only HTTP client spans.
/// </summary>
public sealed class DiscordTokenRedactionProcessor : BaseProcessor<Activity>
{
    public override void OnEnd(Activity activity)
    {
        RedactTags(activity);
        activity.DisplayName = DiscordUrlRedactor.Redact(activity.DisplayName) ?? activity.DisplayName;
        if (activity.StatusDescription != null)
            activity.SetStatus(activity.Status, DiscordUrlRedactor.Redact(activity.StatusDescription));
    }

    private static void RedactTags(Activity activity)
    {
        List<KeyValuePair<string, object?>>? changed = null;
        foreach (var tag in activity.TagObjects)
        {
            if (tag.Value is not string value)
                continue;
            var redacted = DiscordUrlRedactor.Redact(value);
            if (!ReferenceEquals(redacted, value))
                (changed ??= []).Add(new(tag.Key, redacted));
        }
        // Collected first, the tag collection must not be modified while enumerating it.
        foreach (var tag in changed ?? [])
            activity.SetTag(tag.Key, tag.Value);
    }
}
