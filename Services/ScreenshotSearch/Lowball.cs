using System.Text.Json;

namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <summary>The part of the description settings of the mod that is about lowballing, with the same names and defaults</summary>
internal sealed record LowballSettings(int LowballMedUndercut = 0, int LowballLbinUndercut = 10, int LowballNonExactExtraPct = 2,
    int LowballWorstCaseExtraPct = 5, bool LowballHideBreakdown = false, bool LowballHideWorstCase = false)
{
    /// <param name="json">As stored by the mod, empty if the user never changed a setting</param>
    internal static LowballSettings Parse(string json)
    {
        if (json.StartsWith('"'))
            json = JsonSerializer.Deserialize<string>(json)!;
        return string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<LowballSettings>(json) ?? new();
    }
}

internal sealed record PriceEstimate(long Lbin, long Median, float Volume, string? LbinKey, string? MedianKey, string? ItemKey);

/// <param name="Price">What to pay</param>
/// <param name="WorstCase">What to pay if it sells slower than now</param>
/// <param name="Median">How the median was used</param>
/// <param name="Lbin">How the lowest bin was used</param>
/// <param name="Volume">Sales per day</param>
/// <param name="Exact">If the price is from items with the same upgrades</param>
/// <param name="Settings">Settings it is based on</param>
/// <param name="SettingsLoaded">If these are the settings of the user and not the default ones</param>
internal sealed record Lowball(long Price, long WorstCase, Lowball.Source Median, Lowball.Source Lbin, float Volume, bool Exact,
    LowballSettings Settings, bool SettingsLoaded)
{
    private const int SuggestionsDisabled = 100;

    internal sealed record Source(long Value, int Undercut, long Price, long WorstCase, bool Exact);

    /// <summary>Same calculation as the mod shows in the trade menu, see TradeInfoDisplay in SkyApi</summary>
    internal static Lowball? Create(PriceEstimate price, LowballSettings settings, bool settingsLoaded, string? color = null)
    {
        if (settings.LowballMedUndercut == SuggestionsDisabled)
            return null;
        if (color != null)
        {
            // The pricing API can fall back to another color or drop the color from its pricing key.
            var modifier = $"[color, {string.Join(':', Convert.FromHexString(color))}]";
            if (price.ItemKey?.Contains(modifier, StringComparison.Ordinal) != true
                || price.Median > 0 && !MatchesItemKey(price.MedianKey, price.ItemKey)
                || price.Lbin > 0 && !MatchesItemKey(price.LbinKey, price.ItemKey))
                return null;
        }
        var median = Undercut(settings.LowballMedUndercut, price.Median, price.MedianKey, price, settings);
        var lbin = Undercut(settings.LowballLbinUndercut, price.Lbin, price.LbinKey, price, settings);
        var used = lbin.Price > 0 && (median.Price == 0 || lbin.Price < median.Price) ? lbin : median;
        return used.Price <= 0 ? null : new(used.Price, used.WorstCase, median, lbin, price.Volume, used.Exact, settings, settingsLoaded);
    }

    private static Source Undercut(int undercut, long value, string? key, PriceEstimate price, LowballSettings settings)
    {
        if (value < 10_000_000)
            undercut += 2;
        else if (value > 100_000_000)
            undercut -= 2;
        if (value > 1_000_000_000)
            undercut -= 3;
        if (price.Volume <= 1)
            undercut += 3;
        if (price.Volume <= 0.4f)
            undercut += 2;
        var exact = MatchesItemKey(key, price.ItemKey);
        if (!exact)
            undercut += settings.LowballNonExactExtraPct;
        var worstCase = undercut + (price.Volume > 0.4f ? settings.LowballWorstCaseExtraPct : 0);
        return new(value, undercut, (long)(value * (100 - undercut) / 100.0), (long)(value * (100 - worstCase) / 100.0), exact);
    }

    private static bool MatchesItemKey(string? key, string? itemKey) => !string.IsNullOrEmpty(key) && key.Replace("&comb", "") == itemKey;
}
