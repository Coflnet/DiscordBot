namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <summary>Compares text that was read from an image and can have a few wrong letters</summary>
internal static class TextMatch
{
    /// <summary>Lower case letters and digits only, so spelling like "Turbo-Coco" and "turbo_coco" is the same</summary>
    internal static string Normalize(string text)
        => string.Concat(text.Where(c => char.IsLetterOrDigit(c) || c == TooltipReader.Unknown)).ToLowerInvariant();

    /// <returns>1 for the same text, 0 if nothing matches</returns>
    internal static double Similarity(string a, string b)
        => SimilarityNormalized(Normalize(a), Normalize(b));

    internal static double SimilarityNormalized(string a, string b)
    {
        var longest = Math.Max(a.Length, b.Length);
        return longest == 0 ? 0 : 1 - Distance(a, b) / longest;
    }

    internal static T? Best<T>(string text, IEnumerable<T> candidates, Func<T, string> name, double minimum = 0.8) where T : class
        => candidates.Select(c => (Candidate: c, Score: Similarity(text, name(c)))).Where(c => c.Score >= minimum)
            .OrderByDescending(c => c.Score).FirstOrDefault().Candidate;

    // a letter that could not be read is only half wrong
    private static double Distance(string a, string b)
    {
        var rowLength = b.Length + 1;
        Span<double> rows = rowLength <= 64 ? stackalloc double[rowLength * 2] : new double[rowLength * 2];
        var previous = rows[..rowLength];
        var current = rows[rowLength..];
        for (var j = 0; j < rowLength; j++)
            previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1], previous[j]) + 1, previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : a[i - 1] == TooltipReader.Unknown || b[j - 1] == TooltipReader.Unknown ? 0.5 : 1));
            var finished = previous;
            previous = current;
            current = finished;
        }
        return previous[b.Length];
    }
}
