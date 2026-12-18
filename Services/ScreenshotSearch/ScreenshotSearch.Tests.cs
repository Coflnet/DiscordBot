using System.Net;
using System.Text;
using System.Text.Json;
using Coflnet.Discord;
using Coflnet.DiscordBot.Moderation;
using Discord;
using Discord.Interactions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Caching.Memory;
using NUnit.Framework;

namespace Coflnet.DiscordBot.ScreenshotSearch;

public sealed class ScreenshotSearchTests
{
    private static readonly string[] Qualities = ["Any", "PERFECT", "FLAWLESS", "FINE", "FLAWED", "ROUGH"];

    private static readonly Dictionary<string, List<string>> DrillOptions = new()
    {
        ["Reforge"] = ["Any", "None", "fleet", "heated"],
        ["Rarity"] = ["EPIC", "LEGENDARY"],
        ["Recombobulated"] = ["true", "false"],
        ["Stars"] = ["0", "10"],
        ["ultimate_flowstate"] = ["0", "3"],
        ["compact"] = ["0", "10"],
        ["efficiency"] = ["0", "10"],
        ["experience"] = ["0", "10"],
        ["ExperienceEnchant"] = ["0", "5"],
        ["fortune"] = ["0", "4"],
        ["first_strike"] = ["0", "5"],
        ["lapidary"] = ["0", "5"],
        ["looting"] = ["0", "5"],
        ["looting_new"] = ["0", "6"],
        ["prismatic"] = ["0", "5"],
        ["amber0Gem"] = [.. Qualities],
        ["jade0Gem"] = [.. Qualities],
        ["PerfectGemsCount"] = ["0", "5"],
        ["UnlockedSlots"] = ["0", "5"],
        ["UnlockedSlotsMatch"] = ["Any", "JADE_0", "TAG_String: \"JADE_0\"", "None"],
        ["DrillPartEngine"] = ["None", "AMBER_POLISHED_DRILL_ENGINE"],
        ["PowderCoating"] = ["yes"],
        ["PlarvoidBook"] = ["0", "5"]
    };

    private static byte[] Screenshot(string name)
    {
        using var stream = typeof(ScreenshotSearchTests).Assembly.GetManifestResourceStream(name)!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static TooltipReader.Line Line(string text, bool decorated = false)
        => new([new(text, 0, text.Length, 0, 8, text.Length, text.Length) { Columns = [], Decorated = decorated }]);

    private static Dictionary<string, string> Filters(string title, string tier, string prefix, Dictionary<string, List<string>> options,
        IReadOnlyList<Gem> gems, params TooltipReader.Line[] lines)
        => TooltipFilters.Create(new("", "", tier, prefix), title, lines, new(gems.Select(g => new GemSlot(g, true)).ToList()), null, options);

    [TestCase("square-font.png")]
    [TestCase("cropped.png")]
    public async Task FindsItemWithoutFilters(string file)
    {
        var result = await Service().Search(Screenshot(file), "7", new(), default);

        Assert.That(result?.Item.Tag, Is.EqualTo("RIFT_PRISM"));
        Assert.That(result!.Filters, Is.Empty);
    }

    [Test]
    public async Task FindsAllFiltersOfDrill()
    {
        var result = await Service().Search(Screenshot("drill.png"), "7", new(), default);

        Assert.That(result?.Item.Tag, Is.EqualTo("GEMSTONE_DRILL_4"));
        Assert.That(result!.Filters, Is.EquivalentTo(new Dictionary<string, string>
        {
            ["Reforge"] = "fleet",
            ["Recombobulated"] = "true",
            ["ultimate_flowstate"] = "3",
            ["compact"] = "10",
            ["efficiency"] = "10",
            ["ExperienceEnchant"] = "4",
            ["fortune"] = "4",
            ["lapidary"] = "5",
            ["looting_new"] = "6",
            ["prismatic"] = "5",
            ["amber0Gem"] = "PERFECT",
            // only jade, amber never has to be unlocked
            ["UnlockedSlots"] = "1",
            ["PowderCoating"] = "yes",
            ["PlarvoidBook"] = "5"
        }));
        Assert.That(result.TotalCount, Is.EqualTo(1));
        Assert.That(result.Shown.Select(s => s.Text), Is.EqualTo(new[]
            { "1 unlocked gem slot", "Perfect Amber gem", "Recombobulated", "Fortune 4" }));
        Assert.That(result.HiddenCount, Is.EqualTo(10));
        // 20% below the median, the undercut of the user
        Assert.That((result.Lowball!.Price, result.Lowball.SettingsLoaded), Is.EqualTo((40_000_000, true)));
    }

    [Test]
    public async Task ReadsSkyCrypt()
    {
        // a made up item, drawn with the fonts and colors of the website
        var result = await Service().Search(Screenshot("skycrypt.webp"), "7", new(), default);

        Assert.That(result?.Item.Tag, Is.EqualTo("GEMSTONE_DRILL_4"));
        Assert.That(result!.Filters, Is.EquivalentTo(new Dictionary<string, string>
        {
            ["Reforge"] = "fleet",
            ["Stars"] = "8",
            ["Recombobulated"] = "true",
            ["ultimate_flowstate"] = "3",
            ["compact"] = "10",
            ["efficiency"] = "10",
            ["ExperienceEnchant"] = "4",
            ["fortune"] = "4",
            ["lapidary"] = "5",
            ["prismatic"] = "5",
            ["amber0Gem"] = "PERFECT",
            ["jade0Gem"] = "FLAWLESS"
        }));
    }

    [TestCase("locked-slots.png", null)]
    [TestCase("unlocked-slots.png", "2")]
    public async Task TellsLockedAndUnlockedSlotsApart(string file, string? unlocked)
    {
        var result = await Service().Search(Screenshot(file), "7", new(), default);

        Assert.That(result?.Item.Tag, Is.EqualTo("FLAMING_CHESTPLATE"));
        Assert.That(result!.Filters.GetValueOrDefault("UnlockedSlots"), Is.EqualTo(unlocked));
        Assert.That(result.Filters, Has.Count.EqualTo(unlocked == null ? 0 : 1));
    }

    [Test]
    public async Task ReadsStarsAndShiftedRarity()
    {
        var result = await Service().Search(Screenshot("fishing-rod.png"), "7", new(), default);

        Assert.That(result?.Item.Tag, Is.EqualTo("HELLFIRE_ROD"));
        Assert.That(result!.Filters, Is.EquivalentTo(new Dictionary<string, string>
        {
            // five pink stars
            ["Stars"] = "10",
            ["Recombobulated"] = "true",
            ["aquamarine0Gem"] = "PERFECT",
            ["aquamarine1Gem"] = "PERFECT"
        }));
    }

    [Test]
    public async Task OtherFilesAndEmptyImagesFindNothing()
    {
        Assert.That(await Service().Search(Encoding.UTF8.GetBytes("no image"), "7", new(), default), Is.Null);
        // 1x1 png
        var pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        Assert.That(await Service().Search(pixel, "7", new(), default), Is.Null);
    }

    [Test]
    public void ReadsPet()
    {
        var filters = Filters("[Lvl 100] Griffin", "UNKNOWN", "", new()
        {
            ["PetLevel"] = ["1", "200"],
            ["Rarity"] = ["EPIC", "LEGENDARY"],
            ["PetItem"] = ["Any", "DWARF_TURTLE_SHELMET", "PET_ITEM_LUCKY_CLOVER"]
        }, [], Line("LEGENDARY"), Line("Held Item: Lucky Clover"));

        Assert.That(filters, Is.EquivalentTo(new Dictionary<string, string>
        {
            ["PetLevel"] = "100",
            ["Rarity"] = "LEGENDARY",
            ["PetItem"] = "PET_ITEM_LUCKY_CLOVER"
        }));
    }

    [Test]
    public void OtherTextOnScreenIsNotTheName()
    {
        TooltipReader.Run At(string text, int x, int y) => new(text, x, x + text.Length * 6, y, 8, text.Length, text.Length) { Columns = [] };
        TooltipReader.Line[] lines = [new([At("Someone joined the lobby", 5, 10)]), new([At("Buy some items here", 5, 20)]), new([At("More chat", 5, 30)]),
            new([At("Chat next to it", 5, 100), At("Jasper Drill X", 200, 100)]), new([At("Damage: +75", 200, 122)]), new([At("EPIC DRILL", 200, 142)])];

        Assert.That(TooltipFilters.NameCandidates(lines).First().Name, Is.EqualTo("Jasper Drill X"));
    }

    [Test]
    public void NormalRarityIsNotRecombobulated()
        => Assert.That(Filters("Jasper Drill X", "EPIC", "", DrillOptions, [], Line("EPIC DRILL")), Is.Empty);

    [Test]
    public void NameHasTheColorOfTheRarity()
    {
        Rgb pink = new(255, 85, 255), purple = new(170, 0, 170);
        Dictionary<string, string> Read(string title, string tier, Rgb color)
            => Filters(title, tier, "", DrillOptions, [], Line((title[..(title.LastIndexOf(']') + 1)], White), (title[(title.LastIndexOf(']') + 1)..], color)));

        Assert.That(Read("Crown of Avarice", "LEGENDARY", pink), Is.EquivalentTo(new Dictionary<string, string> { ["Recombobulated"] = "true" }));
        Assert.That(Read("Crown of Avarice", "LEGENDARY", Gold), Is.Empty);
        Assert.That(Read("Titanium Drill", "EPIC", purple), Is.Empty);
        Assert.That(Read("Undead Sword", "COMMON", White), Is.Empty);
        Assert.That(Read("[Lvl 100] Griffin", "", Gold), Is.EquivalentTo(new Dictionary<string, string> { ["Rarity"] = "LEGENDARY" }));
    }

    [Test]
    public void ReadsSeveralEnchantmentsPerLineAndParts()
    {
        var filters = Filters("Jasper Drill X", "EPIC", "", DrillOptions, [],
            Line("Compact X. Fortune IV. Fir?t Stri?e IV"), Line("Amber-Polished Drill Engine"), Line("Drill Engine: Not Installed"));

        Assert.That(filters, Is.EquivalentTo(new Dictionary<string, string>
        {
            ["compact"] = "10",
            ["fortune"] = "4",
            ["first_strike"] = "4",
            ["DrillPartEngine"] = "AMBER_POLISHED_DRILL_ENGINE"
        }));
    }

    [Test]
    public void GemsUseTheirSlotThenSharedSlots()
    {
        var options = new Dictionary<string, List<string>>
        {
            ["jade0Gem"] = [.. Qualities],
            ["mining0Gem"] = [.. Qualities],
            ["mining0GemType"] = ["Any", "TOPAZ", "JADE"],
            ["PerfectGemsCount"] = ["0", "5"]
        };

        Assert.That(Filters("", "", "", options, [new("FINE", "JADE"), new("PERFECT", "TOPAZ")]), Is.EquivalentTo(new Dictionary<string, string>
        {
            ["jade0Gem"] = "FINE",
            ["mining0Gem"] = "PERFECT",
            ["mining0GemType"] = "TOPAZ"
        }));
        // without a known type only the number is used
        Assert.That(Filters("", "", "", options, [new("PERFECT", null)]), Is.EquivalentTo(new Dictionary<string, string> { ["PerfectGemsCount"] = "1" }));
    }

    // chat colors, https://minecraft.wiki/w/Formatting_codes
    [TestCase(0xFFFFFF, "ROUGH", "OPAL")]
    [TestCase(0x55FF55, "FLAWED", "JADE")]
    [TestCase(0x5555FF, "FINE", "SAPPHIRE")]
    [TestCase(0xAA00AA, "FLAWLESS", "AMETHYST")]
    [TestCase(0xFFAA00, "PERFECT", "AMBER")]
    [TestCase(0x555555, null, "ONYX")]
    [TestCase(0xAAAAAA, null, "ONYX")]
    [TestCase(0xFF5555, null, "RUBY")]
    [TestCase(0xFF55FF, "FLAWLESS", "JASPER")]
    [TestCase(0xFFFF55, null, "TOPAZ")]
    [TestCase(0xAA0000, null, "CITRINE")]
    [TestCase(0x00AA00, "FLAWED", "PERIDOT")]
    [TestCase(0x00AAAA, null, "AQUAMARINE")]
    public void ColorsOfNormalTooltip(int color, string? quality, string type)
    {
        var rgb = new Rgb((byte)(color >> 16), (byte)(color >> 8), (byte)color);

        Assert.That(GemReader.Quality(rgb), Is.EqualTo(quality));
        Assert.That(GemReader.TypeOfSymbol(rgb), Is.EqualTo(type));
    }

    [Test]
    public async Task ReadsGemIconsOfMod()
    {
        const int scale = 2, width = 180, height = 80, top = 25;
        var icons = new Dictionary<string, Rgb?[]>
        {
            ["PERFECT_AMBER"] = Icon(new(250, 150, 20), (x, y) => Math.Abs(x - 8) + Math.Abs(y - 8) < 7),
            ["FINE_JADE"] = Icon(new(60, 220, 60), (x, y) => x > 3 && x < 12 && y > 1 && y < 14),
            ["EMPTY"] = Icon(new(220, 220, 220), (x, y) => x > 3 && x < 12 && y > 3 && y < 12),
            ["LOCKED"] = Icon(new(110, 110, 110), (x, y) => x > 3 && x < 12 && y > 3 && y < 12)
        };
        var cells = Enumerable.Repeat(new Rgb(20, 10, 30), width * height).ToArray();
        (Rgb Star, string Icon)[] slots = [(new(176, 80, 0), "PERFECT_AMBER"), (new(120, 120, 120), "EMPTY"), (new(30, 60, 190), "FINE_JADE"), (new(60, 60, 60), "LOCKED")];
        for (var slot = 0; slot < slots.Length; slot++)
        {
            var left = width / 2 - (slots.Length * 29 - 3) / 2 + slot * 29;
            for (var i = 0; i < 26; i++)
                foreach (var (x, y) in new[] { (0, i), (25, i), (i, 1), (i, 24) })
                    cells[(top + y) * width + left + x] = slots[slot].Star;
            for (var i = 0; i < 256; i++)
                if (icons[slots[slot].Icon][i] is { } color)
                    cells[(top + 5 + i / 16) * width + left + 5 + i % 16] = color;
        }
        var pixels = new byte[width * height * scale * scale * 3];
        for (var y = 0; y < height * scale; y++)
            for (var x = 0; x < width * scale; x++)
                (pixels[(y * width * scale + x) * 3], pixels[(y * width * scale + x) * 3 + 1], pixels[(y * width * scale + x) * 3 + 2]) =
                    (cells[y / scale * width + x / scale].R, cells[y / scale * width + x / scale].G, cells[y / scale * width + x / scale].B);
        var image = TooltipImage.FromPixels(pixels, width * scale, height * scale);
        var headline = new TooltipReader.Line([new("Gemstones", width / 2 - 25, width / 2 + 25, 10, 8, 9, 100) { Columns = [] }]);

        var found = await GemReader.Read([headline], image, (quality, type) => Task.FromResult(icons.GetValueOrDefault($"{quality}_{type}")));

        Assert.That(image.Scale, Is.EqualTo(scale).Within(0.01));
        Assert.That(found.Gems, Is.EqualTo(new[] { new Gem("PERFECT", "AMBER"), new Gem("FINE", "JADE") }));
        Assert.That((found.Empty, found.Count), Is.EqualTo((1, 4)));
        // end of a description
        var description = new TooltipReader.Line([headline.Runs[0] with { Text = "Gemstones." }]);
        Assert.That((await GemReader.Read([description], image, (_, _) => Task.FromResult<Rgb?[]?>(null))).Count, Is.Zero);
    }

    private static Rgb?[] Icon(Rgb color, Func<int, int, bool> isFilled)
        => Enumerable.Range(0, 256).Select(i => isFilled(i % 16, i / 16) ? color : (Rgb?)null).ToArray();

    [Test]
    public void CommandWorksOutsideOfServers()
    {
        var method = typeof(ScreenshotSearchCommand).GetMethod(nameof(ScreenshotSearchCommand.SearchScreenshot))!;

        var contexts = (CommandContextTypeAttribute)method.GetCustomAttributes(typeof(CommandContextTypeAttribute), false).Single();
        var installs = (IntegrationTypeAttribute)method.GetCustomAttributes(typeof(IntegrationTypeAttribute), false).Single();
        Assert.That(contexts.ContextTypes, Is.EquivalentTo(Enum.GetValues<InteractionContextType>()));
        Assert.That(installs.IntegrationTypes, Does.Contain(ApplicationIntegrationType.UserInstall));
    }

    [Test]
    public void FindsAllSupportedImagesIncludingForwardedAttachmentsInOrder()
    {
        const string prefix = "https://cdn.discordapp.com/attachments/1540479250002355000/1540479250002355001/";
        IAttachment Attachment(string name, string type) => FakeProxy.Create<IAttachment>(
            ("ContentType", type), ("Size", 1000), ("Url", prefix + name));
        IUserMessage Message(params IAttachment[] attachments) => RetentionTestSupport.Message(("Attachments", attachments));
        var message = RetentionTestSupport.Message(
            ("Attachments", new[] { Attachment("scenery.png", "image/png"), Attachment("video.mp4", "video/mp4") }),
            ("ForwardedMessages", new List<MessageSnapshot> { RetentionTestSupport.Snapshot(Message(
                Attachment("chestplate.jpg", "image/jpeg"), Attachment("leggings.webp", "image/webp"), Attachment("boots.png", "image/png"))) }));

        Assert.That(ScreenshotSearchCommand.FindImages(message), Is.EqualTo(new[] { "scenery.png", "chestplate.jpg", "leggings.webp", "boots.png" }
            .Select(name => prefix + name)));
        Assert.That(ScreenshotSearchCommand.FindImages(Message(Attachment("text.txt", "text/plain"))), Is.Empty);
    }

    [Test]
    public void LongLinksAreOnlyInTheTitle()
    {
        var filters = Enumerable.Range(0, 40).ToDictionary(i => $"some_long_enchantment{i}", _ => "10");
        var result = new ScreenshotSearchResult("", new("Hyperion", "HYPERION", null, ""), filters, [], 0, 0, []);

        Assert.That(ScreenshotSearchCommand.CreateEmbed(result).Url, Has.Length.GreaterThan(512));
        Assert.That(((ActionRowComponent)ScreenshotSearchCommand.CreateButtons(result).Components.Single()).Components, Has.Count.EqualTo(1));
    }

    [TestCase("looting_new", "Looting 5", "LOOTING_NEW")]
    [TestCase("ultimate_one_for_all", "One For All 5", "ULTIMATE_ONE_FOR_ALL")]
    [TestCase("ultimate_wise", "Ultimate Wise 5", "ULTIMATE_WISE")]
    [TestCase("ManaStealEnchant", "Mana Steal 5", "MANA_STEAL")]
    [TestCase("gravity", "Gravity 5", "DRAGON_HUNTER")]
    [TestCase("dragon_hunter", "Gravity 5", "DRAGON_HUNTER")]
    [TestCase("bane_of_arthropods", "Bane of Arthropods 5", "BANE_OF_ARTHROPODS")]
    [TestCase("prismatic", "Prismatic 5", "PRISTINE")]
    public void EnchantmentNamesAndPrices(string filter, string text, string tag)
        => Assert.That(FilterNames.Describe(new Dictionary<string, string> { [filter] = "5" }, new Dictionary<string, long> { [tag + ";5"] = 7 }),
            Has.Count.EqualTo(1).And.ItemAt(0).Matches<FilterNames.Entry>(e => e.Text == text && e.Value == 7));

    [Test]
    public void GemsAreCombinedAndMostValuableIsKept()
    {
        var filters = new Dictionary<string, string>
        {
            ["Reforge"] = "fleet",
            ["Stars"] = "5",
            ["fortune"] = "4",
            ["compact"] = "10",
            ["efficiency"] = "10",
            ["dragon_hunter"] = "5",
            ["amber0Gem"] = "PERFECT",
            ["mining0Gem"] = "PERFECT",
            ["mining0GemType"] = "AMBER"
        };
        var prices = new Dictionary<string, long>
        {
            ["FORTUNE;4"] = 10, ["COMPACT;1"] = 400, ["SIL_EX"] = 300, ["DRAGON_HUNTER;6"] = 900, ["PERFECT_AMBER_GEM"] = 1000
        };

        var all = FilterNames.Describe(filters, prices);

        var best = FilterNames.MostValuable(all, 0, 12);
        Assert.That(best.Select(e => (e.Text, e.Value)), Is.EqualTo(new (string, long?)[]
            { ("5 stars", null), ("2x Perfect Amber gem", 2000), ("Efficiency 10", 1500), ("Compact 10", 400), ("Fortune 4", 10) }));
        Assert.That(FilterNames.MostValuable(all, 400, 12), Is.EqualTo(best.Take(3)));
        Assert.That(FilterNames.MostValuable(all, 0, 2), Is.EqualTo(best.Take(2)));
        // all filters of both gems
        Assert.That(best[1].Filters.Select(f => f.Key), Is.EqualTo(new[] { "amber0Gem", "mining0Gem", "mining0GemType" }));
    }

    [Test]
    public void ReplyTellsHowManyFiltersAreHidden()
    {
        var result = new ScreenshotSearchResult("", new("Hyperion", "HYPERION", null, ""), new Dictionary<string, string> { ["looting_new"] = "5" },
            [new("Looting 5", 1, [new("looting_new", "5")])], 18, 0, []);

        Assert.That(ScreenshotSearchCommand.CreateEmbed(result).Description, Does.StartWith("- Looting 5\n-# 18 more recognized filters"));
        Assert.That(ScreenshotSearchCommand.CreateEmbed(result with { Shown = [] }).Description, Does.Contain("18 more recognized filters"));
    }

    [Test]
    public void ThirdLinkOnlyHasTheMostValuableFilters()
    {
        var filters = new Dictionary<string, string> { ["looting_new"] = "5", ["sharpness"] = "5" };
        var result = new ScreenshotSearchResult("", new("Hyperion", "HYPERION", null, ""), filters, [new("Looting 5", 1, [new("looting_new", "5")])], 1, 2, [], true);

        Assert.That(Links(result), Is.EqualTo(new[]
        {
            ("Open search", "https://sky.coflnet.com/auctions?tags=HYPERION&looting_new=5&sharpness=5&Bin=true"),
            ("Most valuable filters", "https://sky.coflnet.com/auctions?tags=HYPERION&looting_new=5&Bin=true"),
            ("Without filters", "https://sky.coflnet.com/auctions?tags=HYPERION&Bin=true")
        }));
        Assert.That(ScreenshotSearchCommand.CreateEmbed(result).Description, Does.Contain("No active BIN auction matches all filters. **2** match the most valuable filters"));
        Assert.That(ScreenshotSearchCommand.OtherFilters(result), Is.EqualTo(new[] { "Sharpness 5" }));
        // it would be the same as the other ones
        Assert.That(Links(result with { HiddenCount = 0 }), Has.Count.EqualTo(2));
        Assert.That(Links(result with { Shown = [], HiddenCount = 2 }), Has.Count.EqualTo(2));
    }

    private static List<(string, string)> Links(ScreenshotSearchResult result)
        => ScreenshotSearchCommand.CreateButtons(result).Components.Cast<ActionRowComponent>().SelectMany(r => r.Components)
            .Cast<ButtonComponent>().Select(b => (b.Label, b.Url)).ToList();

    [Test]
    public void SettingsAreStoredOnTheAccount()
    {
        var account = new DiscordAccountInfo();
        Assert.That(ScreenshotSearchSettings.Load(account), Is.EqualTo(new ScreenshotSearchSettings(0, 12)));

        account.Attributes = new ScreenshotSearchSettings(250_000, 5).ToAttributes();

        Assert.That(ScreenshotSearchSettings.Load(account), Is.EqualTo(new ScreenshotSearchSettings(250_000, 5)));
    }

    // price * (100 - undercut - adjustments for value, volume and similar items), the lower one is used
    [TestCase(2_000_000_000, 1_900_000_000, 5, "a", 1_805_000_000, 1_710_000_000)] // median 10-2-3=5%: 1900M, lbin 10-2-3=5%: 1805M
    [TestCase(50_000_000, 0, 5, "a", 45_000_000, 42_500_000)] // median 10%
    [TestCase(5_000_000, 9_000_000, 1, "a", 4_250_000, 4_000_000)] // median 10+2+3=15%
    [TestCase(5_000_000, 9_000_000, 0.4f, "a", 4_150_000, 4_150_000)] // median 10+2+3+2=17%, the worst case does not get slower
    [TestCase(50_000_000, 60_000_000, 5, "b", 44_000_000, 41_500_000)] // median 10+2=12%, from other items
    public void LowballIsCalculatedLikeInTheMod(long median, long lbin, float volume, string medianKey, long price, long worstCase)
    {
        var lowball = Lowball.Create(new(lbin, median, volume, "a", medianKey, "a"), new(LowballMedUndercut: 10), true)!;

        Assert.That((lowball.Price, lowball.WorstCase, lowball.Exact), Is.EqualTo((price, worstCase, medianKey == "a")));
    }

    [Test]
    public void NoLowballIfDisabledOrWithoutPrice()
    {
        Assert.That(Lowball.Create(new(50_000_000, 50_000_000, 5, "a", "a", "a"), new(LowballMedUndercut: 100), true), Is.Null);
        Assert.That(Lowball.Create(new(0, 0, 0, null, null, "a"), new(), true), Is.Null);
    }

    [TestCase("")]
    [TestCase("""{"Fields":[["LBIN"]],"CustomFormat":null}""")]
    public void UnchangedLowballSettingsAreTheDefaultOnes(string json)
        => Assert.That(LowballSettings.Parse(json), Is.EqualTo(new LowballSettings(0, 10, 2, 5)));

    [Test]
    public void LowballSettingsCanBeEncodedTwice()
        => Assert.That(LowballSettings.Parse(JsonSerializer.Serialize("""{"LowballMedUndercut":15,"LowballHideWorstCase":true}""")),
            Is.EqualTo(new LowballSettings(LowballMedUndercut: 15, LowballHideWorstCase: true)));

    [Test]
    public void ItemHasTheSameDataAsInTheGame()
    {
        var item = ItemData.Create("HYPERION", "MYTHIC", new Dictionary<string, string>
        {
            ["Reforge"] = "Heroic", ["Recombobulated"] = "true", ["Stars"] = "6", ["looting_new"] = "7", ["ManaStealEnchant"] = "3", ["mana_steal"] = "4", ["mana_pool"] = "5",
            ["sapphire0Gem"] = "PERFECT", ["combat0Gem"] = "FINE", ["combat0GemType"] = "JASPER", ["UnlockedSlots"] = "2", ["PerfectGemsCount"] = "1",
            ["DrillPartFuelTank"] = "PERFECTLY_CUT_FUEL_TANK", ["AbilityScroll"] = "IMPLOSION_SCROLL WITHER_SHIELD_SCROLL"
        });

        Assert.That(JsonSerializer.Serialize(item), Is.EqualTo("""
            {"count":1,"nbt":{"minecraft:custom_name":"HYPERION","minecraft:lore":["MYTHIC"],"minecraft:custom_data":{"id":"HYPERION","modifier":"Heroic",
            "rarity_upgrades":1,"upgrade_level":6,"drill_part_fuel_tank":"perfectly_cut_fuel_tank","ability_scroll":["IMPLOSION_SCROLL","WITHER_SHIELD_SCROLL"],
            "enchantments":{"looting_new":7,"mana_steal":3},"attributes":{"mana_steal":4,"mana_pool":5},"gems":{"SAPPHIRE_0":"PERFECT","COMBAT_0":"FINE","COMBAT_0_gem":"JASPER"}}}}
            """.ReplaceLineEndings("")));
    }

    [TestCase(1, "LEGENDARY", 0)]
    [TestCase(100, "LEGENDARY", 25_353_230)]
    [TestCase(100, "COMMON", 5_624_785)]
    [TestCase(200, "LEGENDARY", 210_255_385)]
    public void PetExperienceOfLevel(int level, string rarity, long experience)
        => Assert.That(ItemData.PetExperience(level, rarity), Is.EqualTo(experience));

    [TestCase("Ability: Wither Impact RIGHT CLICK", "IMPLOSION_SCROLL SHADOW_WARP_SCROLL WITHER_SHIELD_SCROLL")]
    [TestCase("Ability: Wither Shield RIGHT CLICK", "WITHER_SHIELD_SCROLL")]
    [TestCase("Ability: Instant Transmission", null)]
    public void FindsAbilityScrolls(string line, string? scrolls)
    {
        var options = new Dictionary<string, List<string>>
        {
            ["AbilityScroll"] = ["Any", "IMPLOSION_SCROLL SHADOW_WARP_SCROLL WITHER_SHIELD_SCROLL", "WITHER_SHIELD_SCROLL", "None"]
        };
        var lines = new[] { new TooltipReader.Line([new(line, 0, 100, 10, 8, 9, 100) { Columns = [] }]) };

        var filters = TooltipFilters.Create(new("Hyperion", "HYPERION", null, ""), "Hyperion", lines, GemSlots.None, null, options);

        Assert.That(filters.GetValueOrDefault("AbilityScroll"), Is.EqualTo(scrolls));
    }

    private static readonly Rgb White = new(255, 255, 255), Yellow = new(255, 255, 85), Gold = new(255, 170, 0), Red = new(255, 85, 85),
        Blue = new(85, 85, 255), Green = new(0, 170, 0);

    /// <summary>A line with parts in different colors</summary>
    private static TooltipReader.Line Line(params (string Text, Rgb Color)[] parts)
    {
        var text = string.Concat(parts.Select(p => p.Text));
        return new([new(text, 0, text.Length * 6, 0, 8, text.Length, text.Length) { Columns = [], Colors = parts.SelectMany(p => Enumerable.Repeat(p.Color, p.Text.Length)).ToList() }]);
    }

    private static Dictionary<string, List<string>> Options(params string[] names) => names.ToDictionary(n => n, _ => new List<string>());

    [Test]
    public void ColoredBonusesAreUpgrades()
    {
        var options = Options("HotPotatoCount", "ArtOfTheWar", "ArtOfPeace", "PowderCoating", "PlarvoidBook", "FarmingForDummies");

        Assert.That(Filters("", "", "", options, [], Line(("Health: +222 ", White), ("(+60) ", Yellow), ("[+40] ", Red), ("(+7)", Blue)),
            Line(("Strength: +30 ", White), ("[+5]", Gold))), Is.EquivalentTo(new Dictionary<string, string>
        {
            ["HotPotatoCount"] = "15",
            ["ArtOfTheWar"] = "yes",
            ["ArtOfPeace"] = "yes"
        }));
        Assert.That(Filters("", "", "", options, [], Line(("Mining Speed: +800 ", White), ("[+500] ", Gold), ("[+30]", Blue)),
            Line(("Farming Fortune: +9 ", White), ("(+5)", Green))), Is.EquivalentTo(new Dictionary<string, string>
        {
            ["PowderCoating"] = "yes",
            ["PlarvoidBook"] = "3",
            ["FarmingForDummies"] = "5"
        }));
        // the mod has the name and the numbers at different sides of the line
        var name = Line(("Mining Speed", White)).Runs[0];
        var numbers = Line(("+3,260 ", Gold), ("[+500] ", Gold), ("[+50]", new(69, 155, 255))).Runs[0];
        Assert.That(Filters("", "", "", options, [], new TooltipReader.Line([name, numbers])), Is.EquivalentTo(new Dictionary<string, string>
        {
            ["PowderCoating"] = "yes",
            ["PlarvoidBook"] = "5"
        }));
        // bonus of the reforge
        Assert.That(Filters("", "", "", options, [], Line(("Health: +222 ", White), ("(+60)", Blue))), Is.Empty);
    }

    // the axe gets twice as much from a booster
    [TestCase("Logs Cut: 59,755", "1")]
    [TestCase("Boosters:", "2")]
    public void ReadsTierOfBooster(string line, string tier)
        => Assert.That(Filters("", "", "", Options("HelixSweep"), [], Line(("Sweep: +35 ", White), ("(+5)", Green)), Line(line))["HelixSweep"], Is.EqualTo(tier));

    [TestCase("(3/10) Pet Candy Used", "Candy", "3")]
    [TestCase("Price paid: 1,000,000 Coins", "WinningBid", "900000-1100000")]
    [TestCase("Coins Consumed: 1,000", "CollectedCoins", "900-1100")]
    [TestCase("Next Upgrade: +215? (14,000/15,000)", "SpiderKills", "12600-15400")]
    [TestCase("Compact VII 80,000", "CompactBlocks", "72000-88000")]
    [TestCase("Kills: 12", "StatsBook", ">0")]
    [TestCase("Current Bonus: +99? Intelligence", "IntelligenceBonus", "99")]
    [TestCase("Mana Cost: 40% of max", "ManaDisintegrator", "10")]
    [TestCase("Mana Cost: 50% of max", "ManaDisintegrator", null)]
    [TestCase("Mana Cost: 1,200? (7?)", "ManaDisintegrator", "7")]
    [TestCase("Mana Cost: 1,200?", "ManaDisintegrator", null)]
    [TestCase("Teleport 12 blocks ahead of", "TunedTransmission", "4")]
    [TestCase("Teleport 8 blocks ahead of", "TunedTransmission", null)]
    [TestCase("Ability: Ether Transmission", "Ethermerge", "yes")]
    [TestCase("SHINY MYTHIC SWORD", "IsShiny", "yes")]
    [TestCase("MYTHIC SWORD", "IsShiny", null)]
    [TestCase("Snow Rune III", "NeveRune", "3")]
    [TestCase("Tentacle Dyed", "DyeItem", "DYE_TENTACLE")]
    public void ReadsUpgradesWithOwnLine(string line, string filter, string? value)
        => Assert.That(Filters("", "", "", Options(filter), [], Line(line)).GetValueOrDefault(filter), Is.EqualTo(value));

    [TestCase("Blue? but Red Abicase", "Model", "BLUE_RED")]
    [TestCase("Sumsung? G3 Abicase", "Model", "SUMSUNG_1")]
    [TestCase("Derp 4th Anniversary Sloth Hat", "PartyHatEmoji", "derp")]
    [TestCase("New Year Cake (Year 7)", "CakeYear", "7")]
    public void ReadsUpgradesFromTheName(string title, string filter, string value)
    {
        var options = new Dictionary<string, List<string>> { [filter] = ["Any", "BLUE_GREEN", "BLUE_RED", "SUMSUNG_1", "SUMSUNG_2", "derp", "None"] };

        Assert.That(Filters(title, "", "", options, [])[filter], Is.EqualTo(value));
    }

    [TestCase("Rare Combat Growth Boost", "PET_ITEM_COMBAT_SKILL_BOOST_RARE")]
    [TestCase("Combat Exp Boost", "PET_ITEM_COMBAT_SKILL_BOOST_RARE")]
    [TestCase("Iron Claws", "PET_ITEM_IRON_CLAWS_COMMON")]
    public void PetItemsHaveOtherNames(string shown, string item)
    {
        var options = new Dictionary<string, List<string>>
        {
            ["PetItem"] = ["PET_ITEM_COMBAT_SKILL_BOOST_COMMON", "PET_ITEM_COMBAT_SKILL_BOOST_RARE", "PET_ITEM_IRON_CLAWS_COMMON"]
        };

        Assert.That(Filters("[Lvl 1] Bee", "", "", options, [], Line(("Held Item: ", Gold), (shown, Blue)))["PetItem"], Is.EqualTo(item));
    }

    [Test]
    public void ReadsNumericEnchantmentsOnArmor()
    {
        var options = new[] { "ultimate_wisdom", "growth", "protection" }.ToDictionary(o => o, _ => new List<string> { "0", "7" });
        var filters = Filters("", "", "", options, [], Line("Wisdom 5, Growth 6, Protection 6"));
        Assert.That(filters, Is.EquivalentTo(new Dictionary<string, string>
        {
            ["ultimate_wisdom"] = "5", ["growth"] = "6", ["protection"] = "6"
        }));
    }

    [Test]
    public void RenamedAttributesUseTheOldFilter()
    {
        var options = new[] { "mending", "vitality", "mana_vampire", "fishing_experience", "ultimate_wisdom" }.ToDictionary(o => o, _ => new List<string> { "0", "10" });

        Assert.That(Filters("", "", "", options, [], Line("Sea Wisdom III, Vitality IV"), Line("Vampiric Vitality II")), Is.EquivalentTo(new Dictionary<string, string>
        {
            ["fishing_experience"] = "3",
            ["mending"] = "4",
            ["mana_vampire"] = "2"
        }));
    }

    [Test]
    public void CounterInNameOfPetIsIgnored()
        => Assert.That(TooltipFilters.ParsePet("[Lvl 100] [10.4k?] Ender Dragon"), Is.EqualTo(("Ender Dragon", 100)));

    [Test]
    public void FraggedItemsHaveSymbolInColorOfTheName()
    {
        var title = Line(("Spirit Mask", Gold)).Runs[0];

        Assert.That(TooltipFilters.IsFragged(title with { Symbol = Gold }), Is.True);
        Assert.That(TooltipFilters.IsFragged(title), Is.False);
        // dyed items have another symbol in front of it, the dye can have the color of the name
        Assert.That(TooltipFilters.IsFragged(title with { Symbol = Blue }), Is.False);
        Assert.That(TooltipFilters.IsFragged(title with { Symbol = Gold }, isDyed: true), Is.False);
        Assert.That(TooltipFilters.IsFragged(title with { Symbol = Gold, HasSecondSymbol = true }, isDyed: true), Is.True);
    }

    [Test]
    public void UsesNamesOfUnlockedSlots()
    {
        var item = new TooltipItem("", "", null, "") { Slots = [new("JASPER_0", true), new("COMBAT_0", true), new("AMBER_0", false)] };
        var slots = new GemSlots([new(null, false), new(null, true), new(null, true)]);
        var options = new Dictionary<string, List<string>> { ["UnlockedSlots"] = ["0", "5"], ["UnlockedSlotsMatch"] = ["Any", "COMBAT_0", "COMBAT_0,JASPER_0", "None"] };

        Assert.That(TooltipFilters.UnlockedSlots(item, slots), Is.EqualTo(new[] { "COMBAT_0" }));
        Assert.That(TooltipFilters.Create(item, "", [], slots, null, options), Is.EquivalentTo(new Dictionary<string, string> { ["UnlockedSlotsMatch"] = "COMBAT_0" }));
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    public void ReadsNumberOfMasterStars(int number)
    {
        const int scale = 2, width = 160, height = 40, top = 10, left = 70;
        var pixels = Enumerable.Repeat((byte)20, width * scale * height * scale * 3).ToArray();
        void Set(int x, int y, Rgb color)
            => (pixels[(y * width * scale + x) * 3], pixels[(y * width * scale + x) * 3 + 1], pixels[(y * width * scale + x) * 3 + 2]) = (color.R, color.G, color.B);
        // something that looks like letters
        for (var y = 0; y < 14; y++)
            for (var x = 0; x < 120; x++)
                if ((x / scale * 7 + y / scale * 5) % 3 == 0)
                    Set(10 + x, top * scale + y, White);
        // these symbols have more details than one game pixel
        for (var symbol = 0; symbol <= 5; symbol++)
            for (var y = 0; y < 15; y++)
                for (var x = 0; x < 15; x++)
                    if (symbol < 5 ? Math.Abs(x - 7) + Math.Abs(y - 7) < 10 : StarReader.Numbers[number - 1].Split('\n')[y][x] == '#')
                        Set((left + symbol * 8) * scale + x, top * scale + y, symbol < 5 ? Gold : Red);

        var image = TooltipImage.FromPixels(pixels, width * scale, height * scale);

        Assert.That(image.Scale, Is.EqualTo(scale).Within(0.01));
        Assert.That(StarReader.Read(new("Item", 5, left - 4, top, 8, 4, 4) { Columns = [] }, image), Is.EqualTo((5 + number).ToString()));
    }

    [Test]
    public void ReplyDoesNotMentionFiltersIfThereAreNone()
    {
        var result = new ScreenshotSearchResult("", new("Rift Prism", "RIFT_PRISM", null, ""), new Dictionary<string, string>(), [], 0, 0, []);

        Assert.That(ScreenshotSearchCommand.CreateEmbed(result).Description,
            Does.StartWith("No filters recognized.\n\nThere is no active BIN auction for this item."));
    }

    [Test]
    public void ReplyTellsWhyThereIsNoLowball()
    {
        var result = new ScreenshotSearchResult("", new("Hyperion", "HYPERION", null, ""), new Dictionary<string, string> { ["Stars"] = "6-10" }, [], 0, 0, []);

        Assert.That(ScreenshotSearchCommand.CreateEmbed(result).Description, Does.Contain("No lowball price, the master star number could not be read."));
    }

    [Test]
    public void PriceKnowsAllUpgrades()
    {
        var item = ItemData.Create("HYPERION", "MYTHIC", new Dictionary<string, string>
        {
            ["Stars"] = "8", ["HotPotatoCount"] = "15", ["ArtOfTheWar"] = "yes", ["WinningBid"] = "900-1100", ["DyeItem"] = "DYE_CHOCOLATE", ["SnakeRune"] = "3", ["RodHook"] = "HOTSPOT_HOOK"
        }, []);
        var data = (Dictionary<string, object>)((Dictionary<string, object>)item["nbt"])["minecraft:custom_data"];

        // otherwise all slots count as unlocked
        Assert.That(data.Remove("timestamp"), Is.True);
        Assert.That(JsonSerializer.Serialize(data), Is.EqualTo("""
            {"id":"HYPERION","upgrade_level":8,"hot_potato_count":15,"art_of_war_count":1,"winning_bid":1000,"dye_item":"DYE_CHOCOLATE","runes":{"SNAKE":3},"hook":{"part":"HOTSPOT_HOOK"}}
            """));
        var pet = ItemData.Create("PET_BEE", "EPIC", new Dictionary<string, string> { ["PetLevel"] = "1", ["Candy"] = "4", ["PetSkin"] = "BEE_RGBEE" });
        Assert.That(JsonSerializer.Serialize(pet), Does.Contain("candyUsed").And.Contain("BEE_RGBEE"));
    }

    [Test]
    public async Task ReusesCatalogueAndMetadataButRefreshesBinListings()
    {
        var api = new FakeApi();
        var service = Service(api);
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => service.Search(Screenshot("cropped.png"), "7", new(), default)));

        Assert.That(results.All(r => r?.Item.Tag == "RIFT_PRISM"), Is.True);
        Assert.That(api.Calls.Count(c => c == "/api/items"), Is.EqualTo(1));
        Assert.That(api.Calls.Count(c => c.StartsWith("/api/filter/options")), Is.EqualTo(1));
        Assert.That(api.Calls.Count(c => c == "/api/prices/neu"), Is.EqualTo(1));
        Assert.That(api.Calls.Count(c => c.Contains("Bin=true&orderBy=LOWEST_PRICE")), Is.EqualTo(2));
        Assert.That(api.Calls.Any(c => c.Contains("/search/")), Is.False);
        var embed = ScreenshotSearchCommand.CreateEmbed(results[0]!);
        Assert.That(embed.Description, Does.Contain("Rift Prism").And.Contain("Report a wrong detection"));
    }

    [Test]
    public async Task SearchesOnlyTheRecognizedMessageDetails()
    {
        var api = new FakeApi();
        var result = await Service(api).Search([], "7", new(), default, "selling 10 star Hellfire Rod dm me");
        Assert.That(result!.Url, Does.EndWith("tags=HELLFIRE_ROD&Stars=10&Bin=true"));
        Assert.That(ScreenshotSearchCommand.CreateEmbed(result).Description, Does.Contain("Read from the message · Hellfire Rod"));
        Assert.That(api.Calls.Any(c => c.Contains("selling") || c == "/api/price/nbt"), Is.False);
    }

    [Test]
    public async Task KeepsColorEvenWhenFilterOptionsAreDown()
    {
        var api = new FakeApi { Override = url => url.StartsWith("/api/filter/") ? new(HttpStatusCode.ServiceUnavailable) : null };
        var result = await Service(api).Search([], "7", new(), default, "selling glitched Flaming Chestplate #17a8c4");
        Assert.That(result!.Url, Does.EndWith("tags=FLAMING_CHESTPLATE&Color=17A8C4&Bin=true"));
        Assert.That(ScreenshotSearchCommand.CreateEmbed(result).Description, Does.Contain("Color #17A8C4"));
        Assert.That(api.Calls.Single(c => c.StartsWith("/api/auctions/")), Does.Contain("Color=17A8C4&Bin=true"));
    }

    [Test]
    public async Task AvoidsBasePriceWhenOnlyTheCaptionIndicatesColor()
    {
        var api = new FakeApi();
        var result = await Service(api).Search(Screenshot("locked-slots.png"), "7", new(), default, "selling black dyed armor");
        Assert.That(result!.ColorUnreadable, Is.True);
        Assert.That(ScreenshotSearchCommand.CreateEmbed(result).Description, Does.Contain("verify the color").And.Not.Contain("could not be loaded"));
        Assert.That(api.Calls.Any(c => c.StartsWith("/api/auctions/") || c == "/api/price/nbt"), Is.False);
    }

    [Test]
    public async Task KeepsSearchLinkWhenOptionalServicesFail()
    {
        var api = new FakeApi
        {
            Override = url => url switch
            {
                "/v2/resources/skyblock/items" or "/api/prices/neu" or "/Settings/7/description" => throw new TaskCanceledException(),
                "/api/price/nbt" => new(HttpStatusCode.ServiceUnavailable),
                _ when url.StartsWith("/api/auctions/") => new(HttpStatusCode.OK) { Content = new StringContent("malformed") },
                _ => null
            }
        };
        var result = await Service(api).Search(Screenshot("drill.png"), "7", new(MaxFilters: 3), default);
        Assert.That(result!.Url, Does.Contain("amber0Gem=PERFECT").And.Contain("Bin=true"));
        Assert.That(result.Shown, Has.Count.EqualTo(3));
        Assert.That(result.TotalCount, Is.Null);
        Assert.That(result.Lowball, Is.Null);
    }

    [Test]
    public async Task MissingOptionsStillOfferItemSearchWithoutQuotingBasePrice()
    {
        var api = new FakeApi { Override = url => url.StartsWith("/api/filter/") ? new(HttpStatusCode.ServiceUnavailable) : null };
        var result = await Service(api).Search(Screenshot("cropped.png"), "7", new(), default);
        Assert.That(result!.FiltersUnavailable, Is.True);
        Assert.That(result.Url, Does.EndWith("tags=RIFT_PRISM&Bin=true"));
        Assert.That(api.Calls, Does.Not.Contain("/api/price/nbt"));
    }

    [Test]
    public async Task NoBidsWhenRetryingWithMostValuableFilters()
    {
        var api = new FakeApi
        {
            Override = url => !url.StartsWith("/api/auctions/") ? null : new(HttpStatusCode.OK)
            {
                Content = new StringContent(url.Contains("efficiency=") ? """{"totalCount":0,"items":[]}"""
                    : """{"totalCount":1,"items":[{"bin":false,"startingBid":1}]}""")
            }
        };
        var result = await Service(api).Search(Screenshot("drill.png"), "7", new(), default);
        Assert.That(api.Calls.Count(c => c.Contains("Bin=true&orderBy=")), Is.EqualTo(2));
        Assert.That(result!.Cheapest, Is.Empty);
        Assert.That(result.TotalCount, Is.Null);
    }

    private static ScreenshotSearchService Service(FakeApi? api = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("API_BASE_URL", "http://api"), new("SETTINGS_BASE_URL", "http://settings")]).Build();
        return new(api ?? new FakeApi(), configuration, NullLogger<ScreenshotSearchService>.Instance, new MemoryCache(new MemoryCacheOptions()));
    }

    /// <summary>Knows the items of the screenshots and some of their filters</summary>
    private sealed class FakeApi : HttpMessageHandler, IHttpClientFactory
    {
        internal readonly List<string> Calls = [];
        internal Func<string, HttpResponseMessage?>? Override;
        public HttpClient CreateClient(string name) => new(this, false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
            lock (Calls)
                Calls.Add(url);
            if (Override?.Invoke(url) is { } custom)
                return Task.FromResult(custom);
            object response = url switch
            {
                "/api/items" => new ItemCatalog.Entry[]
                {
                    new("Rift Prism", "RIFT_PRISM"), new("Jasper Drill X", "GEMSTONE_DRILL_4"),
                    new("Flaming Chestplate", "FLAMING_CHESTPLATE"), new("Hellfire Rod", "HELLFIRE_ROD")
                },
                "/api/item/RIFT_PRISM/details" or "/api/item/FLAMING_CHESTPLATE/details" => new { tier = "RARE" },
                "/api/item/GEMSTONE_DRILL_4/details" => new { tier = "EPIC" },
                "/api/item/HELLFIRE_ROD/details" => new { tier = "LEGENDARY" },
                "/api/filter/options?itemTag=FLAMING_CHESTPLATE" => new[]
                {
                    new { name = "UnlockedSlots", options = new[] { "0", "5" } },
                    new { name = "UnlockedSlotsMatch", options = new[] { "Any", "AQUAMARINE_0", "AQUAMARINE_0,COMBAT_0", "None" } },
                    new { name = "aquamarine0Gem", options = Qualities },
                    new { name = "combat0Gem", options = Qualities }
                },
                "/api/filter/options?itemTag=HELLFIRE_ROD" => new[]
                {
                    new { name = "Stars", options = new[] { "0", "10" } },
                    new { name = "Recombobulated", options = new[] { "true", "false" } },
                    new { name = "aquamarine0Gem", options = Qualities },
                    new { name = "aquamarine1Gem", options = Qualities }
                },
                "/api/filter/options?itemTag=RIFT_PRISM" => new[] { new { name = "Recombobulated", options = new[] { "true", "false" } } },
                "/api/filter/options?itemTag=GEMSTONE_DRILL_4" => DrillOptions.Select(o => new { name = o.Key, options = o.Value }),
                "/api/prices/neu" => new Dictionary<string, long> { ["PERFECT_AMBER_GEM"] = 30, ["RECOMBOBULATOR_3000"] = 20, ["FORTUNE;4"] = 10 },
                "/api/price/nbt" => new[] { new { lbin = 60_000_000, median = 50_000_000, volume = 5, lbinKey = "a", medianKey = "a", itemKey = "a" } },
                "/Settings/7/description" => new { LowballMedUndercut = 20 },
                "/v2/resources/skyblock/items" => new { items = Array.Empty<object>() },
                _ when url.StartsWith("/api/auctions/active/filter?tags=") => new
                {
                    totalCount = 1,
                    items = new[] { new { uuid = "a", itemName = "Item", startingBid = 5, highestBidAmount = 0, bin = true } }
                },
                _ => throw new InvalidOperationException("Unexpected request " + url)
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(response), Encoding.UTF8, "application/json")
            });
        }
    }
}
