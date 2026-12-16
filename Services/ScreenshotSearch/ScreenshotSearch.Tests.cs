using System.Net;
using System.Text;
using System.Text.Json;
using Coflnet.Discord;
using Coflnet.DiscordBot.Moderation;
using Discord;
using Discord.Interactions;
using Microsoft.Extensions.Logging.Abstractions;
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
        ["ultimate_flowstate"] = ["0", "3"],
        ["compact"] = ["0", "10"],
        ["efficiency"] = ["0", "10"],
        ["experience"] = ["0", "10"],
        ["ExperienceEnchant"] = ["0", "5"],
        ["fortune"] = ["0", "4"],
        ["lapidary"] = ["0", "5"],
        ["looting"] = ["0", "5"],
        ["looting_new"] = ["0", "6"],
        ["prismatic"] = ["0", "5"],
        ["amber0Gem"] = [.. Qualities],
        ["jade0Gem"] = [.. Qualities],
        ["PerfectGemsCount"] = ["0", "5"],
        ["DrillPartEngine"] = ["None", "AMBER_POLISHED_DRILL_ENGINE"]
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
        => TooltipFilters.Create(new("", "", tier, prefix), title, lines, gems, options);

    [TestCase("square-font.png")]
    [TestCase("cropped.png")]
    public async Task FindsItemWithoutFilters(string file)
    {
        var result = await Service().Search(Screenshot(file), default);

        Assert.That(result?.Item.Tag, Is.EqualTo("RIFT_PRISM"));
        Assert.That(result!.Filters, Is.Empty);
    }

    [Test]
    public async Task FindsAllFiltersOfDrill()
    {
        var result = await Service().Search(Screenshot("drill.png"), default);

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
            ["amber0Gem"] = "PERFECT"
        }));
        Assert.That(result.TotalCount, Is.EqualTo(1));
    }

    [Test]
    public async Task OtherFilesAndEmptyImagesFindNothing()
    {
        Assert.That(await Service().Search(Encoding.UTF8.GetBytes("no image"), default), Is.Null);
        // 1x1 png
        var pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        Assert.That(await Service().Search(pixel, default), Is.Null);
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

        Assert.That(TooltipFilters.NameCandidates(lines).First(), Is.EqualTo("Jasper Drill X"));
    }

    [Test]
    public void NormalRarityIsNotRecombobulated()
        => Assert.That(Filters("Jasper Drill X", "EPIC", "", DrillOptions, [], Line("EPIC DRILL")), Is.Empty);

    [Test]
    public void ReadsSeveralEnchantmentsPerLineAndParts()
    {
        var filters = Filters("Jasper Drill X", "EPIC", "", DrillOptions, [],
            Line("Compact X, Fortune IV"), Line("Amber-Polished Drill Engine"), Line("Drill Engine: Not Installed"));

        Assert.That(filters, Is.EquivalentTo(new Dictionary<string, string>
        {
            ["compact"] = "10",
            ["fortune"] = "4",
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
        const int scale = 2, width = 150, height = 80, top = 25;
        var icons = new Dictionary<string, Rgb?[]>
        {
            ["PERFECT_AMBER"] = Icon(new(250, 150, 20), (x, y) => Math.Abs(x - 8) + Math.Abs(y - 8) < 7),
            ["FINE_JADE"] = Icon(new(60, 220, 60), (x, y) => x > 3 && x < 12 && y > 1 && y < 14)
        };
        var cells = Enumerable.Repeat(new Rgb(20, 10, 30), width * height).ToArray();
        // an empty slot in the middle
        (Rgb Star, string? Icon)[] slots = [(new(176, 80, 0), "PERFECT_AMBER"), (new(90, 90, 90), null), (new(30, 60, 190), "FINE_JADE")];
        for (var slot = 0; slot < slots.Length; slot++)
        {
            var left = width / 2 - (slots.Length * 29 - 3) / 2 + slot * 29;
            for (var i = 0; i < 26; i++)
                foreach (var (x, y) in new[] { (0, i), (25, i), (i, 1), (i, 24) })
                    cells[(top + y) * width + left + x] = slots[slot].Star;
            for (var i = 0; i < 256 && slots[slot].Icon != null; i++)
                if (icons[slots[slot].Icon!][i] is { } color)
                    cells[(top + 5 + i / 16) * width + left + 5 + i % 16] = color;
        }
        var pixels = new byte[width * height * scale * scale * 3];
        for (var y = 0; y < height * scale; y++)
            for (var x = 0; x < width * scale; x++)
                (pixels[(y * width * scale + x) * 3], pixels[(y * width * scale + x) * 3 + 1], pixels[(y * width * scale + x) * 3 + 2]) =
                    (cells[y / scale * width + x / scale].R, cells[y / scale * width + x / scale].G, cells[y / scale * width + x / scale].B);
        var image = TooltipImage.FromPixels(pixels, width * scale, height * scale);
        var headline = new TooltipReader.Line([new("Gemstones", width / 2 - 25, width / 2 + 25, 10, 8, 9, 100) { Columns = [] }]);

        var gems = await GemReader.Read([headline], image, (quality, type) => Task.FromResult(icons.GetValueOrDefault($"{quality}_{type}")));

        Assert.That(image.Scale, Is.EqualTo(scale).Within(0.01));
        Assert.That(gems, Is.EqualTo(new[] { new Gem("PERFECT", "AMBER"), new Gem("FINE", "JADE") }));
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
    public void FindsImageOfMessageAndForwardedMessage()
    {
        const string url = "https://cdn.discordapp.com/attachments/1540479250002355000/1540479250002355001/item.png";
        IAttachment Attachment(string type) => FakeProxy.Create<IAttachment>(("ContentType", type), ("Size", 1000), ("Url", url));
        IUserMessage Message(params IAttachment[] attachments) => RetentionTestSupport.Message(("Attachments", attachments));
        var forward = RetentionTestSupport.Message(("Attachments", Array.Empty<IAttachment>()),
            ("ForwardedMessages", new List<MessageSnapshot> { RetentionTestSupport.Snapshot(Message(Attachment("image/png"))) }));

        Assert.That(ScreenshotSearchCommand.FindImage(Message(Attachment("text/plain"), Attachment("image/png"))), Is.EqualTo(url));
        Assert.That(ScreenshotSearchCommand.FindImage(forward), Is.EqualTo(url));
        Assert.That(ScreenshotSearchCommand.FindImage(Message(Attachment("video/mp4"))), Is.Null);
    }

    [Test]
    public void LongLinksAreOnlyInTheTitle()
    {
        var filters = Enumerable.Range(0, 40).ToDictionary(i => $"some_long_enchantment{i}", _ => "10");
        var result = new ScreenshotSearchResult("", new("Hyperion", "HYPERION", null, ""), filters, 0, []);

        Assert.That(ScreenshotSearchCommand.CreateEmbed(result).Url, Has.Length.GreaterThan(512));
        Assert.That(((ActionRowComponent)ScreenshotSearchCommand.CreateButtons(result).Components.Single()).Components, Has.Count.EqualTo(1));
    }

    private static ScreenshotSearchService Service()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("API_BASE_URL", "http://api")]).Build();
        return new(new FakeApi(), configuration, NullLogger<ScreenshotSearchService>.Instance);
    }

    /// <summary>Knows two items and the filters of the drill</summary>
    private sealed class FakeApi : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
            object response = url switch
            {
                "/api/item/search/Rift Prism" => new[] { new { name = "Rift Prism", id = "RIFT_PRISM", type = "item", tier = "RARE" } },
                "/api/item/search/Jasper Drill X" => new[] { new { name = "Jasper Drill X", id = "GEMSTONE_DRILL_4", type = "item", tier = "EPIC" } },
                "/api/filter/options?itemTag=RIFT_PRISM" => new[] { new { name = "Recombobulated", options = new[] { "true", "false" } } },
                "/api/filter/options?itemTag=GEMSTONE_DRILL_4" => DrillOptions.Select(o => new { name = o.Key, options = o.Value }),
                _ when url.StartsWith("/api/item/search/") => Array.Empty<object>(),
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
