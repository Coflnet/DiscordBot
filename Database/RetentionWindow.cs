using Discord;

namespace Coflnet.DiscordBot.Moderation;

/// <summary>Day-partition arithmetic of the 48 hour retention window.</summary>
public static class RetentionWindow
{
    public const int Seconds = 172800;
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(Seconds);

    public static int DayOf(DateTimeOffset time) => DateOnly.FromDateTime(time.UtcDateTime).DayNumber;

    public static int DayOf(ulong snowflake) => DayOf(SnowflakeUtils.FromSnowflake(snowflake));

    public static ulong CutoffId(DateTimeOffset now) => SnowflakeUtils.ToSnowflake(now - Duration);

    /// <summary>What remains of the 48 hours counted from the message id, 0 or less when it is over.</summary>
    public static int RemainingSeconds(ulong messageId, DateTimeOffset now)
    {
        var expires = SnowflakeUtils.FromSnowflake(messageId) + Duration;
        return (int)Math.Min(Seconds, Math.Floor((expires - now).TotalSeconds));
    }

    /// <summary>
    /// Day partitions that can hold messages older than <paramref name="beforeId"/> and still inside
    /// the window, newest first. Ids from the future are clamped to now so the walk stays at most 3 days.
    /// </summary>
    public static IReadOnlyList<int> DaysToQuery(ulong beforeId, DateTimeOffset now)
    {
        var cutoff = now - Duration;
        var beforeTime = SnowflakeUtils.FromSnowflake(beforeId);
        if (beforeTime <= cutoff)
            return [];
        var newest = beforeTime < now ? beforeTime : now;
        var days = new List<int>();
        for (var day = DayOf(newest); day >= DayOf(cutoff); day--)
            days.Add(day);
        return days;
    }
}
