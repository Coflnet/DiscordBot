using System.Globalization;

namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <param name="MinCraftCost">Filters have to add more coins than this to count as valuable</param>
/// <param name="MaxFilters">How many filters count as valuable at most</param>
internal sealed record ScreenshotSearchSettings(long MinCraftCost = 0, int MaxFilters = 12)
{
    internal const int HighestMaxFilters = 25;
    private const string MinCraftCostKey = "screenshotMinCraftCost", MaxFiltersKey = "screenshotMaxFilters";

    internal static ScreenshotSearchSettings Load(DiscordAccountInfo account)
    {
        var settings = new ScreenshotSearchSettings();
        return new(long.TryParse(account.Attributes?.GetValueOrDefault(MinCraftCostKey), CultureInfo.InvariantCulture, out var min) ? min : settings.MinCraftCost,
            int.TryParse(account.Attributes?.GetValueOrDefault(MaxFiltersKey), CultureInfo.InvariantCulture, out var max) ? max : settings.MaxFilters);
    }

    internal void Store(DiscordAccountInfo account)
    {
        account.Attributes ??= [];
        account.Attributes[MinCraftCostKey] = MinCraftCost.ToString(CultureInfo.InvariantCulture);
        account.Attributes[MaxFiltersKey] = MaxFilters.ToString(CultureInfo.InvariantCulture);
    }
}
