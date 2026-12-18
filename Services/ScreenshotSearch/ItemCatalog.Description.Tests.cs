using NUnit.Framework;

namespace Coflnet.DiscordBot.ScreenshotSearch;

public sealed class ItemDescriptionTests
{
    private static readonly ItemCatalog Catalog = new([
        new("Maxor's Boots", "SPEED_WITHER_BOOTS"),
        new("Wither Goggles", "WITHER_GOGGLES"),
        new("Hyperion", "HYPERION"),
        new("⭐ Precursor Drone", "PET_PRECURSOR_DRONE"),
        new("Tier Boost", "PET_ITEM_TIER_BOOST"),
        new("Tier Boost Core", "PET_ITEM_TIER_BOOST_DROP"),
        new("Cyberpunk Wither Goggles Skin", "WITHER_GOGGLES_CYBERPUNK"),
        new("Frozen Ring", "FROZEN_RING"),
        new("Frozen Wing", "FROZEN_WING")
    ]);

    [TestCase("selling 10 star maxors boots with ice skates rune", "SPEED_WITHER_BOOTS")]
    [TestCase("selling tier booster precursor drone", "PET_PRECURSOR_DRONE")]
    [TestCase("selling cyberpunk applied wither goggles dm me", "WITHER_GOGGLES")]
    [TestCase("wts: wither gogles for 1b", "WITHER_GOGGLES")]
    [TestCase("selling hyperion dm me", "HYPERION")]
    [TestCase("selling tier boost core", "PET_ITEM_TIER_BOOST_DROP")]
    public void FindsTheItemDescribedInASale(string text, string tag)
        => Assert.That(Catalog.FindDescription(text)?.Item.Tag, Is.EqualTo(tag));

    [TestCase("has anyone ever tried this before")]
    [TestCase("selling frozen bing")]
    public void IgnoresUnmatchedAndAmbiguousDescriptions(string text)
        => Assert.That(Catalog.FindDescription(text), Is.Null);

    [TestCase("selling 10 star maxors boots with ice skates rune", "IceSkatesRune", ">0")]
    [TestCase("selling 10-star maxors boots with ice skates rune III", "IceSkatesRune", "3")]
    [TestCase("selling tier booster precursor drone", "PetItem", "PET_ITEM_TIER_BOOST")]
    [TestCase("selling cyberpunk applied wither goggles dm me", "Skin", "WITHER_GOGGLES_CYBERPUNK")]
    [TestCase("selling necrotic wither goggles", "Reforge", "necrotic")]
    public void ExtractsOnlySupportedFilters(string text, string key, string expected)
    {
        var options = new Dictionary<string, List<string>>
        {
            ["IceSkatesRune"] = ["0", "3"],
            ["Reforge"] = ["Any", "None", "necrotic"],
            ["PetItem"] = ["Any", "PET_ITEM_TIER_BOOST"],
            ["Skin"] = ["Any", "WITHER_GOGGLES_CYBERPUNK"]
        };
        var item = Catalog.FindDescription(text)!.Value.Item;
        var filters = new Dictionary<string, string>();
        Catalog.AddDescriptionFilters(text, item, options, filters);
        Assert.That(filters, Is.EquivalentTo(new Dictionary<string, string> { [key] = expected }));
    }

    [Test]
    public void ExtractsTheStatedStarCount()
    {
        var item = Catalog.FindDescription("selling 10 star maxors boots")!.Value.Item;
        var filters = new Dictionary<string, string>();
        Catalog.AddDescriptionFilters("selling 10 star maxors boots", item, new Dictionary<string, List<string>> { ["Stars"] = ["0", "10"] }, filters);
        Assert.That(filters, Is.EquivalentTo(new Dictionary<string, string> { ["Stars"] = "10" }));
    }
}
