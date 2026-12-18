using NUnit.Framework;

namespace Coflnet.DiscordBot.ScreenshotSearch;

[TestFixture]
public sealed class ItemCatalogTests
{
    [TestCase("Fabled Daedalus Blade", false, "DAEDALUS_AXE", "Daedalus Blade", "Fabled")]
    [TestCase("Fabled Daedalus Blade", true, "STARRED_DAEDALUS_AXE", "⚚ Daedalus Blade", "Fabled")]
    [TestCase("Shiny Fabled Daedalus Bl?de", true, "STARRED_DAEDALUS_AXE", "⚚ Daedalus Blade", "Shiny Fabled")]
    [TestCase("Strong Dragon Helmet", false, "STRONG_DRAGON_HELMET", "Strong Dragon Helmet", "")]
    [TestCase("Refined Pulse Heirloom", false, "PULSE_RING", "Pulse Ring", "Refined")]
    [TestCase("Necron's Blade (Unrefined)", false, "NECRON_BLADE", "Necron's Blade (Unrefined)", "")]
    [TestCase("New Year Cake (Year 7)", false, "NEW_YEAR_CAKE", "New Year Cake", "")]
    [TestCase("[Lvl 100] [10.4k] Ender Dragon", false, "PET_ENDER_DRAGON", "Ender Dragon Pet", "")]
    public void FindsItemsFromTheCatalogue(string title, bool fragged, string tag, string name, string prefix)
    {
        var catalog = new ItemCatalog([
            new("Daedalus Blade", "STARRED_DAEDALUS_AXE"),
            new("Daedalus Blade", "DAEDALUS_AXE"),
            new("Strong Dragon Helmet", "STRONG_DRAGON_HELMET"),
            new("Pulse Ring", "PULSE_RING"),
            new("Necron's Blade (Unrefined)", "NECRON_BLADE"),
            new("New Year Cake", "NEW_YEAR_CAKE"),
            new("⭐ Ender Dragon", "PET_ENDER_DRAGON"),
        ]);

        Assert.That(catalog.FindItem(title, fragged), Is.EqualTo(new TooltipItem(name, tag, null, prefix)));
    }

    [Test]
    public void PrefersExactNamesBeforeFuzzyMatches()
    {
        var catalog = new ItemCatalog([
            new("Beach Chair", "BEACH_CHAIR"),
            new("Beach Chair+", "BEACH_CHAIR_PLUS"),
            new("Luxx Beach Chair+", "LUXX_BEACH_CHAIR_PLUS"),
        ]);

        var item = catalog.FindItem("Luxe Beach Chair+", false);

        Assert.That((item?.Tag, item?.Prefix), Is.EqualTo(("BEACH_CHAIR_PLUS", "Luxe")));
    }

    [Test]
    public void LeavesEquallyPlausibleTagsUnmatched()
    {
        var catalog = new ItemCatalog([
            new("God Potion", "GOD_POTION"),
            new("God Potion", "GOD_POTION_2"),
            new("Frozen Ring", "FROZEN_RING"),
            new("Frozen Wing", "FROZEN_WING"),
        ]);

        Assert.That(catalog.FindItem("God Potion", false), Is.Null);
        Assert.That(catalog.FindItem("Frozen ?ing", false), Is.Null);
    }

    [TestCase("Void Conqueror Enderm?n Skin", true, "PET_SKIN_ENDERMAN_SLAYER")]
    [TestCase("Aqua Sheep Skin", true, "PET_SKIN_SHEEP_AQUA")]
    [TestCase("Celestial Necron's Helmet Skin", false, "NECRON_CELESTIAL")]
    [TestCase("Void Conqueror Enderman Skin", false, null)]
    public void FindsSkinsInTheRequestedCategory(string name, bool pet, string? tag)
    {
        var catalog = new ItemCatalog([
            new("Void Conqueror Enderman Skin", "PET_SKIN_ENDERMAN_SLAYER"),
            new("AquaSheep", "PET_SKIN_SHEEP_AQUA"),
            new("Celestial Necron's Helmet Skin", "NECRON_CELESTIAL"),
        ]);

        Assert.That(catalog.FindSkin(name, pet), Is.EqualTo(tag));
    }
}
