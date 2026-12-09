using Coflnet.Payments.Client.Model;
using NUnit.Framework;

namespace Coflnet.Discord;

public class CommandsTests
{
    [Test]
    public void TransactionsDescriptionStartsWithBalance()
    {
        var transactions = new[]
        {
            new ExternalTransaction("12", "premium", "ref-1", -1800, new DateTime(2026, 9, 1)),
            new ExternalTransaction("13", "topup", "ref-2", 5400, new DateTime(2026, 9, 2))
        };

        var description = global::Commands.TransactionsDescription(
            new User(balance: 3600, availableBalance: 3600), transactions);

        var lines = description.Split('\n');
        Assert.Multiple(() =>
        {
            Assert.That(lines[0], Is.EqualTo("Balance: **3,600** CoflCoins"));
            Assert.That(lines, Has.Length.EqualTo(4));
            Assert.That(lines[2], Does.StartWith("12 ").And.EndWith("-1800 premium - ref-1"));
            Assert.That(lines[3], Does.StartWith("13 ").And.EndWith("5400 topup - ref-2"));
        });
    }

    [Test]
    public void TransactionsDescriptionShowsAvailableBalanceWhenReserved()
    {
        var description = global::Commands.TransactionsDescription(
            new User(balance: 3600, availableBalance: 1800), Array.Empty<ExternalTransaction>());

        Assert.That(description.Split('\n')[0],
            Is.EqualTo("Balance: **3,600** CoflCoins (available: **1,800**)"));
    }

    private static readonly DateTime SlotNow = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
    private const string MainUuid = "0123456789abcdef0123456789abcdef";
    private const string AltUuid = "fedcba9876543210fedcba9876543210";

    private static TierSlotAccess Slot(long id, string owner, DateTime expires,
        string assignedUserId = null, string minecraftUuid = null)
        => new(id, owner, "premium_plus", expires, assignedUserId, minecraftUuid, 1, true, null);

    private static global::Commands.TierSlotOverview Overview(
        TierSlotAccess[] owned = null, TierSlotAccess[] received = null,
        Dictionary<string, List<TierSlotAccess>> byAccount = null)
        => new(owned ?? Array.Empty<TierSlotAccess>(), received ?? Array.Empty<TierSlotAccess>(),
            byAccount ?? new Dictionary<string, List<TierSlotAccess>>(),
            new Dictionary<string, string> { [MainUuid] = "FinnMain" });

    [Test]
    public void TierSlotsDescriptionLeadsWithSlotsOnLinkedMinecraftAccounts()
    {
        var own = Slot(48, "75126", new DateTime(2027, 1, 4, 22, 29, 43, DateTimeKind.Utc), minecraftUuid: MainUuid);
        var gifted = Slot(7, "999", new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc), minecraftUuid: AltUuid, assignedUserId: "75126");
        var expired = Slot(6, "999", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), minecraftUuid: AltUuid);
        var overview = Overview(owned: new[] { own }, byAccount: new()
        {
            [MainUuid] = new() { own },
            [AltUuid] = new() { gifted, expired }
        });

        var lines = global::Commands.TierSlotsDescription("75126", overview, SlotNow).Split('\n');

        Assert.That(lines, Is.EqualTo(new[]
        {
            "Premium on linked Minecraft accounts: **2**",
            $"`{AltUuid}`: #7 premium_plus until 2026-12-31 00:00 UTC, from user 999 (only for user 75126)",
            "`FinnMain`: #48 premium_plus until 2027-01-04 22:29 UTC, own slot",
            "Premium slots owned: **1** active",
            "#48 premium_plus until 2027-01-04 22:29 UTC → mc `FinnMain`"
        }));
    }

    [Test]
    public void TierSlotsDescriptionListsOwnedSlotTargetsAndAccountAssignmentsByOthers()
    {
        var owned = new[]
        {
            Slot(49, "75126", new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc), assignedUserId: "1234"),
            Slot(50, "75126", new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc)),
            Slot(51, "75126", new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), assignedUserId: "1234")
        };
        var received = new[]
        {
            Slot(7, "999", new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc), assignedUserId: "75126"),
            Slot(8, "75126", new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc), assignedUserId: "75126")
        };

        var lines = global::Commands.TierSlotsDescription("75126", Overview(owned, received), SlotNow).Split('\n');

        Assert.That(lines, Is.EqualTo(new[]
        {
            "Premium on linked Minecraft accounts: **0** (no linked accounts)",
            "Premium slots owned: **2** active, 1 expired",
            "#49 premium_plus until 2026-12-20 00:00 UTC → user 1234",
            "#50 premium_plus until 2026-12-30 00:00 UTC → unassigned",
            "Assigned to this account by others: **1**",
            "#7 premium_plus until 2026-12-31 00:00 UTC from user 999"
        }));
    }

    [Test]
    public void TierSlotsDescriptionCapsLongListsAndReportsLoadFailure()
    {
        var owned = Enumerable.Range(1, 12)
            .Select(i => Slot(i, "1", SlotNow.AddDays(i), assignedUserId: "2")).ToArray();

        var lines = global::Commands.TierSlotsDescription("1", Overview(owned), SlotNow).Split('\n');

        Assert.Multiple(() =>
        {
            Assert.That(lines, Has.Length.EqualTo(2 + global::Commands.MaxListedSlots + 1));
            Assert.That(lines[^1], Is.EqualTo("… 2 more"));
            Assert.That(global::Commands.TierSlotsDescription("1", null, SlotNow),
                Is.EqualTo("Premium slots: could not be loaded"));
        });
    }

    [Test]
    public void NormalizeMinecraftUuidAcceptsDashedAndPlainForms()
    {
        Assert.Multiple(() =>
        {
            Assert.That(global::Commands.NormalizeMinecraftUuid("01234567-89ab-cdef-0123-456789ABCDEF"), Is.EqualTo(MainUuid));
            Assert.That(global::Commands.NormalizeMinecraftUuid(MainUuid), Is.EqualTo(MainUuid));
            Assert.That(global::Commands.NormalizeMinecraftUuid("not-a-uuid"), Is.Null);
            Assert.That(global::Commands.NormalizeMinecraftUuid(null), Is.Null);
        });
    }

    [Test]
    public void ChatModeratorNeedsModeratorRoleIdInCoflnetGuild()
    {
        const ulong coflnet = IssueEvidenceService.CoflnetGuildId;
        const ulong otherGuild = 1234567890123456789;
        var moderatorRole = global::Commands.ChatModeratorRoleIds[0];
        const ulong otherRole = 1111111111111111111;

        Assert.Multiple(() =>
        {
            Assert.That(global::Commands.IsChatModerator(coflnet, new[] { otherRole, moderatorRole }), Is.True);
            Assert.That(global::Commands.IsChatModerator(coflnet, new[] { otherRole }), Is.False);
            Assert.That(global::Commands.IsChatModerator(coflnet, Array.Empty<ulong>()), Is.False);
            Assert.That(global::Commands.IsChatModerator(coflnet, null), Is.False);
            Assert.That(global::Commands.IsChatModerator(otherGuild, new[] { moderatorRole }), Is.False);
            Assert.That(global::Commands.IsChatModerator(null, new[] { moderatorRole }), Is.False);
        });
    }
}
