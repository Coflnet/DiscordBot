using Discord;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Coflnet.Sky.McConnect.Api;
using Discord.Interactions;
using Discord.Rest;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Coflnet.Discord;

public class CreatorPayoutCommandsTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Test]
    public async Task PayoutCommandsAreRegisteredInTheCreatorGroup()
    {
        using var interactions = new InteractionService(new DiscordRestClient());
        using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton((Persistence)RuntimeHelpers.GetUninitializedObject(typeof(Persistence)))
            .AddSingleton((DiscordHandler)RuntimeHelpers.GetUninitializedObject(typeof(DiscordHandler)))
            .AddSingleton<IConnectApi>((ConnectApi)RuntimeHelpers.GetUninitializedObject(typeof(ConnectApi)))
            .AddSingleton((CreatorOnboardingClient)RuntimeHelpers.GetUninitializedObject(typeof(CreatorOnboardingClient)))
            .AddSingleton((RewardLedgerClient)RuntimeHelpers.GetUninitializedObject(typeof(RewardLedgerClient)))
            .BuildServiceProvider();
        var module = await interactions.AddModuleAsync<CreatorReviewCommands>(services);
        var commands = module.SlashCommands.ToDictionary(item => item.Name);

        Assert.Multiple(() =>
        {
            Assert.That(commands["payout-request"].Parameters.Select(p => p.Name), Is.EquivalentTo(new[]
                { "user", "invoice_number", "amount", "name", "address", "bank_details", "vat_id", "period" }));
            Assert.That(commands["payout-request"].Parameters.Any(p => p.IsRequired), Is.False,
                "Creators run it for themselves without any option.");
            Assert.That(commands["payout-request"].Parameters.All(p => p.Description.Length <= 100), Is.True);
            Assert.That(commands["payout-request"].Parameters, Has.Count.LessThanOrEqualTo(25));
            Assert.That(commands["payout-request"].Parameters.Single(p => p.Name == "address").Description, Does.Contain(";"));
            Assert.That(commands["payout-request"].Parameters.Single(p => p.Name == "bank_details").Description, Does.Contain(";"));
            Assert.That(commands["payout-complete"].Parameters.Where(p => p.IsRequired).Select(p => p.Name),
                Is.EquivalentTo(new[] { "user", "payment_reference" }));
            Assert.That(commands["payout-complete"].Parameters.Select(p => p.Name),
                Is.EqualTo(new[] { "user", "payment_reference", "invoice_number", "paid_on" }));
            Assert.That(commands["payout-check"].Parameters.Select(p => p.Name), Is.EqualTo(new[]
                { "user", "decision", "invoice_number", "identity", "sales", "amount", "payee_account", "sanctions",
                    "tax", "rights", "tax_statement", "note" }));
            Assert.That(commands["payout-check"].Parameters.Where(p => p.IsRequired).Select(p => p.Name),
                Is.EqualTo(new[] { "user", "decision", "invoice_number" }));
            Assert.That(commands["payout-check"].Parameters.All(p => p.Description.Length <= 100), Is.True);
            Assert.That(commands["payout-check"].Parameters.Single(p => p.Name == "decision").Choices.Select(c => c.Value),
                Is.EqualTo(new[] { "approve", "reject" }));
            Assert.That(commands["payout-check"].Parameters.Single(p => p.Name == "identity").DefaultValue, Is.EqualTo(false));
            Assert.That(commands["payout-complete"].Parameters.All(p => p.Description.Length <= 100), Is.True);
            Assert.That(commands["payout-status"].Parameters.Select(p => p.Name), Is.EquivalentTo(new[] { "user" }));
            Assert.That(module.ModalCommands.Select(item => item.Name), Has.Some.Contain("creator-payout"));
        });
    }

    [Test]
    public async Task EveryPayoutCommandIsAvailableInTheBotDm()
    {
        using var interactions = new InteractionService(new DiscordRestClient());
        using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton((Persistence)RuntimeHelpers.GetUninitializedObject(typeof(Persistence)))
            .AddSingleton((DiscordHandler)RuntimeHelpers.GetUninitializedObject(typeof(DiscordHandler)))
            .AddSingleton<IConnectApi>((ConnectApi)RuntimeHelpers.GetUninitializedObject(typeof(ConnectApi)))
            .AddSingleton((CreatorOnboardingClient)RuntimeHelpers.GetUninitializedObject(typeof(CreatorOnboardingClient)))
            .AddSingleton((RewardLedgerClient)RuntimeHelpers.GetUninitializedObject(typeof(RewardLedgerClient)))
            .BuildServiceProvider();
        var module = await interactions.AddModuleAsync<CreatorReviewCommands>(services);
        var group = typeof(CreatorReviewCommands);
        // Method level overrides would replace the group's contexts, so none may exist.
        foreach (var name in new[] { "PayoutRequest", "PayoutStatus", "PayoutCheck", "PayoutComplete" })
        {
            var method = group.GetMethod(name)!;
            Assert.That(method.GetCustomAttributes(typeof(CommandContextTypeAttribute), false), Is.Empty, name);
            Assert.That(method.GetCustomAttributes(typeof(IntegrationTypeAttribute), false), Is.Empty, name);
            Assert.That(method.GetCustomAttributes(typeof(RequireContextAttribute), false), Is.Empty, name);
        }
        var contexts = group.GetCustomAttribute<CommandContextTypeAttribute>()!.ContextTypes;
        Assert.That(contexts, Does.Contain(InteractionContextType.BotDm));
        Assert.That(module.SlashCommands.Select(item => item.Name),
            Is.SupersetOf(new[] { "payout-request", "payout-status", "payout-check", "payout-complete", "balance", "apply" }));
    }

    [Test]
    public void PayoutRequestAuthorisationFollowsTheRule()
    {
        var reviewer = CreatorReviewCommands.ReviewerId;
        Assert.Multiple(() =>
        {
            Assert.That(CreatorPayoutDocumentService.IsAuthorizedForPayoutRequest(reviewer, 42, true), Is.True);
            Assert.That(CreatorPayoutDocumentService.IsAuthorizedForPayoutRequest(reviewer, 42, false), Is.True);
            Assert.That(CreatorPayoutDocumentService.IsAuthorizedForPayoutRequest(42, 42, false), Is.True);
            Assert.That(CreatorPayoutDocumentService.IsAuthorizedForPayoutRequest(42, 43, false), Is.False);
            Assert.That(CreatorPayoutDocumentService.IsAuthorizedForPayoutRequest(42, 42, true), Is.False);
        });
    }

    [Test]
    public void GeneratedInvoiceNumbersAreStableValidAndFitTheCustomId()
    {
        var day = new DateTime(2026, 10, 10, 23, 59, 0, DateTimeKind.Utc);
        var number = CreatorPayoutDocumentService.GenerateInvoiceNumber("acct-1", day);
        Assert.Multiple(() =>
        {
            Assert.That(number, Does.Match("^SB-20261010-[0-9A-F]{6}$"));
            Assert.That(CreatorPayoutDocumentService.ValidateInvoiceNumber(number), Is.Null);
            Assert.That(CreatorPayoutDocumentService.GenerateInvoiceNumber("acct-1", day.AddHours(-3)), Is.EqualTo(number));
            Assert.That(CreatorPayoutDocumentService.GenerateInvoiceNumber("acct-2", day), Is.Not.EqualTo(number));
            Assert.That(CreatorPayoutDocumentService.GenerateInvoiceNumber("acct-1", day.AddDays(1)), Is.Not.EqualTo(number));
            var parts = CreatorPayoutMessages.EncodeModalId(5, null, null).Split(':');
            Assert.That(parts[2], Is.EqualTo("-"));
            Assert.That(CreatorPayoutMessages.EncodeModalId(ulong.MaxValue, number, long.MaxValue).Length, Is.LessThan(100));
        });
    }

    [Test]
    public void CreatorConfirmationHidesInternalDetails()
    {
        var text = CreatorPayoutMessages.CreatorConfirmation(7000, "SB-20261010-ABCDEF");
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("70.00 EUR").And.Contain("SB-20261010-ABCDEF"));
            Assert.That(text, Does.Contain("By submitting this request you accept this self-billing invoice."));
            Assert.That(text, Does.Not.Contain("IBAN").And.Not.Contain(Sha).And.Not.Contain("discord:payout-request"));
            Assert.That(CreatorPayoutMessages.CreatorConfirmation(7000, "X-1-2", false), Does.Contain("contact support"));
        });
    }

    [Test]
    public void ReviewerDmNamesTheRequesterAndTheNextStep()
    {
        var text = CreatorPayoutMessages.PayoutRequestReply(
            7000, "Jane Doe", ["IBAN GB29"], "SB-1-2", "acct-1", "discord:payout-request:SB-1-2", Sha, 0,
            requestedBy: CreatorPayoutMessages.RequestedBy(5, 5));
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.StartWith("Payout request, not checked yet: **70.00 EUR**"));
            Assert.That(text, Does.Contain("IBAN GB29").And.Contain("Requested by: <@5>"));
            Assert.That(text, Does.Contain("**Do not pay yet.**").And.Contain("/creator payout-check")
                .And.Contain("Pay only after approval"));
            Assert.That(text, Does.Contain("/creator payout-complete"));
            Assert.That(CreatorPayoutMessages.RequestedBy(9, 5), Does.Contain("on behalf of <@5>"));
        });
    }

    [Test]
    public void CreatorsGetFriendlyMessages()
    {
        Assert.That(CreatorPayoutDocumentService.ValidateAmount(5000, 5000, 7000, true), Does.Contain("20.00 more is needed"));
        Assert.That(CreatorPayoutDocumentService.ValidateOnboarding(
            Review(CreatorOnboardingStatus.Approved, CreatorTaxDocumentRoute.UsSettlement), DateTime.UtcNow.AddDays(-1), true),
            Does.StartWith("Your tax document route is UsSettlement"));
    }

    [Test]
    public void OnlyTheNamedReviewerPassesTheGateOfThePayoutCommands()
    {
        Assert.That(CreatorReviewCommands.IsAuthorizedReviewer(1), Is.False);
        Assert.That(CreatorReviewCommands.IsAuthorizedReviewer(CreatorReviewCommands.ReviewerId), Is.True);
    }

    [Test]
    public void EvidenceJsonHasExactlyTheServerKeysAndNetArithmetic()
    {
        var json = CreatorPayoutDocumentService.BuildEvidenceJson(7000, 0, 0, 0, "selfbilling:SB-2026-0001", Sha);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Multiple(() =>
        {
            Assert.That(root.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[]
            {
                "grossEurCents", "creatorVatEurCents", "withholdingTaxEurCents",
                "solidaritySurchargeEurCents", "netEurCents",
                "payoutEvidenceReference", "payoutEvidenceSha256"
            }));
            Assert.That(root.GetProperty("netEurCents").GetInt64(), Is.EqualTo(7000));
            Assert.That(json.Length, Is.LessThan(4000));
        });
        using var withTax = JsonDocument.Parse(CreatorPayoutDocumentService.BuildEvidenceJson(7000, 100, 50, 20, "a:b", Sha));
        Assert.That(withTax.RootElement.GetProperty("netEurCents").GetInt64(), Is.EqualTo(7030));
    }

    [Test]
    public void PayoutDetailsCarryTheNamespacedPaymentReference()
    {
        using var doc = JsonDocument.Parse(CreatorPayoutDocumentService.BuildPayoutDetailsJson(
            " paypal:TX1 ", new DateOnly(2026, 1, 2)));
        Assert.That(doc.RootElement.EnumerateObject().Select(p => p.Name),
            Is.EqualTo(new[] { "paymentReference", "paidOn" }));
        Assert.That(doc.RootElement.GetProperty("paidOn").GetString(), Is.EqualTo("2026-01-02"));
        Assert.That(doc.RootElement.GetProperty("paymentReference").GetString(), Is.EqualTo("paypal:TX1"));
    }

    [Test]
    public void BookingJsonMatchesTheContractAndExcludesIdentity()
    {
        var pdf = CreatorPayoutDocumentService.RenderPdf(Input());
        var sha = CreatorPayoutDocumentService.Sha256Hex(pdf);
        var json = CreatorPayoutDocumentService.BuildBookingJson(
            "SB-2026-0001", new DateOnly(2026, 10, 10), 7000, "acct-1", "GB", sha);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Multiple(() =>
        {
            Assert.That(root.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[]
            {
                "schemaVersion", "provider", "payoutId", "voucherNumber", "voucherDate", "currency",
                "grossCents", "creatorVatCents", "withholdingTaxCents", "solidaritySurchargeCents",
                "netCents", "rewardAccountId", "creatorCountry", "taxDocumentRoute", "reverseCharge",
                "ledgerReference", "evidence"
            }));
            Assert.That(root.GetProperty("schemaVersion").GetInt32(), Is.EqualTo(1));
            Assert.That(root.GetProperty("voucherDate").GetString(), Is.EqualTo("2026-10-10"));
            Assert.That(root.GetProperty("taxDocumentRoute").GetString(), Is.EqualTo("UkSelfBilling"));
            Assert.That(root.GetProperty("reverseCharge").GetBoolean(), Is.True);
            Assert.That(root.GetProperty("ledgerReference").GetString(), Is.EqualTo("discord:payout-request:SB-2026-0001"));
            Assert.That(root.GetProperty("evidence").GetProperty("pdf").GetString(), Is.EqualTo("SB-2026-0001.pdf"));
            Assert.That(root.GetProperty("evidence").GetProperty("pdfSha256").GetString(), Is.EqualTo(sha));
            Assert.That(json, Does.Not.Contain("Jane").And.Not.Contain("GB29"));
        });
    }

    [Test]
    public void PdfWithBankDetailsIsGenerated()
    {
        var pdf = CreatorPayoutDocumentService.RenderPdf(Input());
        Assert.That(pdf, Is.Not.Empty);
        Assert.That(System.Text.Encoding.ASCII.GetString(pdf, 0, 4), Is.EqualTo("%PDF"));
    }

    [Test]
    public void ValidationHelpersRejectBadInput()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CreatorPayoutDocumentService.ValidateAmount(6999, 10000, 7000), Does.Contain("below"));
            Assert.That(CreatorPayoutDocumentService.ValidateAmount(7001, 7000, 7000), Does.Contain("exceeds"));
            Assert.That(CreatorPayoutDocumentService.ValidateAmount(7000, 7000, 7000), Is.Null);
            Assert.That(CreatorPayoutDocumentService.ValidatePaymentReference("TX1"), Is.Not.Null);
            Assert.That(CreatorPayoutDocumentService.ValidatePaymentReference("paypal:"), Is.Not.Null);
            Assert.That(CreatorPayoutDocumentService.ValidatePaymentReference("paypal:TX1"), Is.Null);
            Assert.That(CreatorPayoutDocumentService.ToCents(70.005m), Is.Null);
            Assert.That(CreatorPayoutDocumentService.ToCents(70m), Is.EqualTo(7000));
            Assert.That(CreatorPayoutDocumentService.ValidateInvoiceNumber("a/b"), Is.Not.Null);
            Assert.That(CreatorPayoutDocumentService.ParseAddress("A;B\\nC"), Is.EqualTo(new[] { "A", "B", "C" }));
        });
    }

    [Test]
    public void OnboardingMustBeApprovedUkSelfBilling()
    {
        var approved = Review(CreatorOnboardingStatus.Approved, CreatorTaxDocumentRoute.UkSelfBilling);
        var now = new DateTime(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc);
        Assert.Multiple(() =>
        {
            Assert.That(CreatorPayoutDocumentService.ValidateOnboarding(approved, now), Is.Null);
            Assert.That(CreatorPayoutDocumentService.ValidateOnboarding(null, now), Is.Not.Null);
            Assert.That(CreatorPayoutDocumentService.ValidateOnboarding(
                Review(CreatorOnboardingStatus.Pending, CreatorTaxDocumentRoute.UkSelfBilling), now), Does.Contain("Pending"));
            Assert.That(CreatorPayoutDocumentService.ValidateOnboarding(
                Review(CreatorOnboardingStatus.Approved, CreatorTaxDocumentRoute.UsSettlement), now), Does.Contain("UsSettlement"));
        });
    }

    [Test]
    public void ModalCustomIdRoundTrips()
    {
        var id = CreatorPayoutMessages.EncodeModalId(267680402594988033, "SB-2026-0001", 7000);
        var parts = id.Split(':');
        Assert.That(id.Length, Is.LessThan(100));
        Assert.That(CreatorPayoutMessages.TryDecodeModalId(parts[1], parts[2], parts[3], out var user, out var cents, out var invoice), Is.True);
        Assert.That(invoice, Is.EqualTo("SB-2026-0001"));
        Assert.That((user, cents), Is.EqualTo((267680402594988033UL, (long?)7000)));
        var none = CreatorPayoutMessages.EncodeModalId(5, null, null).Split(':');
        Assert.That(CreatorPayoutMessages.TryDecodeModalId(none[1], none[2], none[3], out _, out cents, out invoice), Is.True);
        Assert.That(cents, Is.Null);
        Assert.That(invoice, Is.Null, "the generate marker decodes to null");
        Assert.That(CreatorPayoutMessages.TryDecodeModalId("x", "SB-2026-0001", "-", out _, out _, out _), Is.False);
        Assert.That(CreatorPayoutMessages.TryDecodeModalId("5", "SB-2026-0001", "-5", out _, out _, out _), Is.False);
    }

    [Test]
    public void PayoutRequestReplyLeadsWithAmountAndShowsBankDetails()
    {
        var text = CreatorPayoutMessages.PayoutRequestReply(
            7000, "Jane Doe", ["Jane Doe", "IBAN GB29 NWBK 6016 1331 9268 19"],
            "SB-2026-0001", "acct-1", "discord:payout-request:SB-2026-0001", Sha, 1250);
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.StartWith("Payout request, not checked yet: **70.00 EUR** for Jane Doe"));
            Assert.That(text, Does.Contain("IBAN GB29 NWBK 6016 1331 9268 19"));
            Assert.That(text, Does.Contain("SB-2026-0001").And.Contain("acct-1").And.Contain(Sha));
            Assert.That(text, Does.Contain("Remaining available balance: **12.50 EUR**"));
        });
    }

    [Test]
    public void PayoutCompleteReplyStatesAmountAndBalance()
    {
        var text = CreatorPayoutMessages.PayoutCompleteReply(
            7000, "SB-2026-0001", "paypal:TX1", new DateOnly(2026, 1, 2), new("a", "EUR", 0, 500, 0, 500, 7000));
        Assert.That(text, Does.StartWith("Booked as paid: **70.00 EUR**").And.Contain("available 5.00 EUR")
            .And.Contain("Paid on: 2026-01-02"));
    }

    [Test]
    public void StatusBelowThresholdShowsMissingAmount()
    {
        var text = CreatorPayoutMessages.StatusReply(
            new("a", "EUR", 100, 5000, 0, 5000, 7000),
            Review(CreatorOnboardingStatus.Approved, CreatorTaxDocumentRoute.UkSelfBilling), []);
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("not reached"));
            Assert.That(text, Does.Contain("0.00 EUR payable, 20.00 EUR missing"));
            Assert.That(text, Does.Contain("UkSelfBilling, country GB"));
            Assert.That(text, Does.Contain("Open payout requests: none"));
        });
    }

    [Test]
    public void StatusAtThresholdShowsPayableAndOpenRequest()
    {
        var request = new RewardLedgerEntryInfo(Guid.NewGuid(), "discord:payout-request:SB-1", 4, 7000, "r", DateTime.UtcNow);
        var closed = new RewardLedgerEntryInfo(Guid.NewGuid(), "discord:payout-request:SB-0", 4, 7000, "r", DateTime.UtcNow);
        var paid = new RewardLedgerEntryInfo(Guid.NewGuid(), "discord:payout:SB-0", 5, -7000, "r", DateTime.UtcNow, closed.Id);
        var text = CreatorPayoutMessages.StatusReply(
            new("a", "EUR", 0, 14000, 7000, 7000, 7000), null, [closed, paid, request]);
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("(reached)"));
            Assert.That(text, Does.Contain("**70.00 EUR** payable now"));
            Assert.That(text, Does.Contain("discord:payout-request:SB-1").And.Not.Contain("SB-0"));
            Assert.That(CreatorPayoutMessages.OpenRequests([closed, paid, request]), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void FindOpenRequestSkipsPaidRequests()
    {
        var request = new RewardLedgerEntryInfo(Guid.NewGuid(), "discord:payout-request:SB-1", 4, 7000, "r", DateTime.UtcNow);
        var paid = new RewardLedgerEntryInfo(Guid.NewGuid(), "discord:payout:SB-1", 5, -7000, "r", DateTime.UtcNow, request.Id);
        Assert.Multiple(() =>
        {
            Assert.That(CreatorPayoutDocumentService.FindOpenRequest([request], "SB-1").Request, Is.EqualTo(request));
            Assert.That(CreatorPayoutDocumentService.FindOpenRequest([request, paid], "SB-1").Error, Does.Contain("already"));
            Assert.That(CreatorPayoutDocumentService.FindOpenRequest(
                [request, Cancelled(request), Req("discord:payout-request:SB-1-2")], "SB-1").Request, Is.Null);
            Assert.That(CreatorPayoutDocumentService.FindOpenRequest([], "SB-1").Error, Does.Contain("No payout request"));
        });
    }

    [Test]
    public void DefaultPeriodStartsAfterTheLastPayout()
    {
        var ledger = new[]
        {
            new RewardLedgerEntryInfo(Guid.NewGuid(), "a", 2, 100, "r", new DateTime(2026, 1, 5)),
            new RewardLedgerEntryInfo(Guid.NewGuid(), "p", 5, -100, "r", new DateTime(2026, 2, 1)),
            new RewardLedgerEntryInfo(Guid.NewGuid(), "b", 2, 100, "r", new DateTime(2026, 3, 7)),
            new RewardLedgerEntryInfo(Guid.NewGuid(), "c", 3, 100, "r", new DateTime(2026, 4, 9)),
        };
        Assert.That(CreatorPayoutDocumentService.DefaultPeriod(ledger, new DateOnly(2026, 10, 10)),
            Is.EqualTo("2026-03-07 – 2026-10-10"));
    }

    private static PayoutInvoiceInput Input() => new(
        "SB-2026-0001", new DateOnly(2026, 10, 10), "2026-09-01 – 2026-10-10",
        "Jane Doe", ["1 High Street", "London"], "GB", null,
        ["Jane Doe", "IBAN GB29 NWBK 6016 1331 9268 19"],
        new("Example GmbH", "Street 1;12345 City", "DE123456789"),
        7000, "acct-1", "discord:payout-request:SB-2026-0001");

    private static CreatorReview Review(CreatorOnboardingStatus status, CreatorTaxDocumentRoute route) => new(
        Guid.NewGuid(), "acct-1", "uuid", status, "GB", "GB", CreatorSellerType.Business,
        "GB-ENG", CreatorCapacityStatus.AdultDeclared, route, "v", null, null, null, null,
        "e:1", Sha, "rev", DateTime.UtcNow, "rule", null, "r");

    private static CreatorReview Review(CreatorOnboardingStatus status, CreatorTaxDocumentRoute route, CreatorSellerType seller) =>
        Review(status, route) with { SellerType = seller };

    private static PayoutInvoiceInput StatementInput() => Input() with { Route = PayoutRoute.Statement, InvoiceNumber = "PS-20261010-ABCDEF" };

    [Test]
    public void RouteTableAllowsOnlyTheSupportedRoutesAndNamesTheRest()
    {
        var now = DateTime.UtcNow;
        Assert.Multiple(() =>
        {
            Assert.That(CreatorPayoutDocumentService.ValidateOnboarding(
                Review(CreatorOnboardingStatus.Approved, CreatorTaxDocumentRoute.Statement, CreatorSellerType.Individual), now), Is.Null);
            Assert.That(CreatorPayoutDocumentService.ValidateOnboarding(
                Review(CreatorOnboardingStatus.Approved, CreatorTaxDocumentRoute.UkSelfBilling, CreatorSellerType.Business), now), Is.Null);
            Assert.That(CreatorPayoutDocumentService.ValidateOnboarding(
                Review(CreatorOnboardingStatus.Approved, CreatorTaxDocumentRoute.CreatorInvoice), now),
                Does.Contain("CreatorInvoice").And.Contain("their own invoice"));
            Assert.That(CreatorPayoutDocumentService.ValidateOnboarding(
                Review(CreatorOnboardingStatus.Approved, CreatorTaxDocumentRoute.NotApplicable), now), Does.Contain("NotApplicable"));
            Assert.That(CreatorPayoutDocumentService.ValidateOnboarding(
                Review(CreatorOnboardingStatus.Approved, CreatorTaxDocumentRoute.UsSettlement), now), Does.Contain("UsSettlement"));
            Assert.That(CreatorPayoutDocumentService.ValidateOnboarding(
                Review(CreatorOnboardingStatus.Approved, CreatorTaxDocumentRoute.Statement, CreatorSellerType.Business), now),
                Does.Contain("inconsistent"));
        });
    }

    [Test]
    public void StatementPdfIsGeneratedWithoutReverseChargeWording()
    {
        var pdf = CreatorPayoutDocumentService.RenderPdf(StatementInput() with { CreatorVatId = "GB1" });
        Assert.That(System.Text.Encoding.ASCII.GetString(pdf, 0, 4), Is.EqualTo("%PDF"));
        Assert.That(PayoutRoute.Statement.DocumentTitle, Is.EqualTo("Payout statement (Abrechnung)"));
        Assert.That(PayoutRoute.Statement.ReverseCharge, Is.False);
        Assert.That(PayoutRoute.Statement.VatNote, Does.Not.Contain("13b"));
        Assert.That(PayoutRoute.Statement.StatementText, Is.Null);
    }

    [Test]
    public void VatIdIsRefusedOnStatementOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CreatorPayoutDocumentService.ValidateCreatorVatId(PayoutRoute.Statement, "GB123"), Does.Contain("different tax route"));
            Assert.That(CreatorPayoutDocumentService.ValidateCreatorVatId(PayoutRoute.Statement, " "), Is.Null);
            Assert.That(CreatorPayoutDocumentService.ValidateCreatorVatId(PayoutRoute.UkSelfBilling, "GB123"), Is.Null);
        });
    }

    [Test]
    public void StatementEvidenceAndBookingUseTheStatementRoute()
    {
        var number = "PS-20261010-ABCDEF";
        var pdf = CreatorPayoutDocumentService.RenderPdf(StatementInput());
        var sha = CreatorPayoutDocumentService.Sha256Hex(pdf);
        using var evidence = JsonDocument.Parse(CreatorPayoutDocumentService.BuildEvidenceJson(
            7000, 0, 0, 0, CreatorPayoutDocumentService.EvidenceReference(number, PayoutRoute.Statement), sha));
        using var booking = JsonDocument.Parse(CreatorPayoutDocumentService.BuildBookingJson(
            number, new DateOnly(2026, 10, 10), 7000, "acct-1", "GB", sha, PayoutRoute.Statement));
        Assert.Multiple(() =>
        {
            Assert.That(evidence.RootElement.GetProperty("payoutEvidenceReference").GetString(), Is.EqualTo("statement:" + number));
            Assert.That(evidence.RootElement.GetProperty("netEurCents").GetInt64(), Is.EqualTo(7000));
            Assert.That(booking.RootElement.GetProperty("taxDocumentRoute").GetString(), Is.EqualTo("Statement"));
            Assert.That(booking.RootElement.GetProperty("reverseCharge").GetBoolean(), Is.False);
            Assert.That(booking.RootElement.GetProperty("evidence").GetProperty("pdfSha256").GetString(), Is.EqualTo(sha));
            Assert.That(booking.RootElement.GetProperty("ledgerReference").GetString(), Is.EqualTo("discord:payout-request:" + number));
        });
    }

    [Test]
    public void GeneratedPrefixFollowsTheRoute()
    {
        var day = new DateTime(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc);
        var statement = CreatorPayoutDocumentService.GenerateInvoiceNumber("acct-1", day, PayoutRoute.Statement);
        Assert.Multiple(() =>
        {
            Assert.That(statement, Does.Match("^PS-20261010-[0-9A-F]{6}$"));
            Assert.That(CreatorPayoutDocumentService.GenerateInvoiceNumber("acct-1", day, PayoutRoute.UkSelfBilling), Does.StartWith("SB-"));
            Assert.That(CreatorPayoutDocumentService.ValidateInvoiceNumber(statement), Is.Null);
        });
    }

    [Test]
    public void ConfirmationAndReviewerTextNameTheDocumentType()
    {
        var statement = CreatorPayoutMessages.CreatorConfirmation(7000, "PS-1-2", true, PayoutRoute.Statement);
        var selfBilling = CreatorPayoutMessages.CreatorConfirmation(7000, "SB-1-2");
        var reviewer = CreatorPayoutMessages.PayoutRequestReply(
            7000, "Jane", ["IBAN"], "PS-1-2", "a", "discord:payout-request:PS-1-2", Sha, 0, route: PayoutRoute.Statement);
        Assert.Multiple(() =>
        {
            Assert.That(statement, Does.Contain("Your payout statement is attached.")
                .And.Contain("By submitting this request you confirm this payout statement."));
            Assert.That(statement, Does.Not.Contain("self-billing"));
            Assert.That(selfBilling, Does.Contain("By submitting this request you accept this self-billing invoice."));
            Assert.That(reviewer, Does.Contain("payout statement (route Statement)"));
        });
    }

    private static RewardLedgerEntryInfo Req(string reference, long cents = 7000) =>
        new(Guid.NewGuid(), reference, 4, cents, "r", DateTime.UtcNow);

    [Test]
    public void CompleteWithoutNumberSelectsOnlyASingleOpenRequest()
    {
        var one = Req("discord:payout-request:SB-20261010-AAAAAA");
        var paid = Req("discord:payout-request:SB-OLD");
        var close = new RewardLedgerEntryInfo(Guid.NewGuid(), "discord:payout:SB-OLD", 5, -7000, "r", DateTime.UtcNow, paid.Id);
        var two = Req("discord:payout-request:PS-20261011-BBBBBB", 8000);
        var foreign = Req("other:tool:1");
        Assert.Multiple(() =>
        {
            var single = CreatorPayoutDocumentService.SelectOpenRequest([one, paid, close], null);
            Assert.That(single.Request, Is.EqualTo(one));
            Assert.That(single.InvoiceNumber, Is.EqualTo("SB-20261010-AAAAAA"));

            var several = CreatorPayoutDocumentService.SelectOpenRequest([one, two], "");
            Assert.That(several.Request, Is.Null);
            Assert.That(several.Error, Does.Contain("pass `invoice_number`").And.Contain("SB-20261010-AAAAAA")
                .And.Contain("70.00 EUR").And.Contain("PS-20261011-BBBBBB").And.Contain("80.00 EUR"));

            Assert.That(CreatorPayoutDocumentService.SelectOpenRequest([paid, close], null).Error, Does.Contain("No open payout request"));
            Assert.That(CreatorPayoutDocumentService.SelectOpenRequest([], null).Request, Is.Null);

            var withForeign = CreatorPayoutDocumentService.SelectOpenRequest([one, foreign], null);
            Assert.That(withForeign.Request, Is.Null, "a foreign open request makes auto-selection ambiguous");
            Assert.That(withForeign.Error, Does.Contain("other:tool:1").And.Contain("not completable here"));
            Assert.That(CreatorPayoutDocumentService.SelectOpenRequest([foreign], null).Error, Does.Contain("cannot be completed here"));

            var supplied = CreatorPayoutDocumentService.SelectOpenRequest([one, two], "PS-20261011-BBBBBB");
            Assert.That(supplied.Request, Is.EqualTo(two));
            Assert.That(supplied.InvoiceNumber, Is.EqualTo("PS-20261011-BBBBBB"));
        });
    }

    [Test]
    public void ReviewerTextShowsTheInvoiceNumberRightAfterTheAmount()
    {
        var text = CreatorPayoutMessages.PayoutRequestReply(
            7000, "Jane", ["IBAN"], "PS-20261010-ABCDEF", "a", "discord:payout-request:PS-20261010-ABCDEF", Sha, 0);
        Assert.That(text.Split('\n')[1], Is.EqualTo("Invoice number: `PS-20261010-ABCDEF`"));
    }

    private static readonly PayoutChecks AllChecks = new(true, true, true, true, true, true, true);
    private static readonly DateTime Now = new(2026, 10, 10, 12, 0, 0, DateTimeKind.Utc);

    private static readonly Guid ReviewId = Guid.NewGuid();

    private static CreatorReview Resident(string residence, string taxResidence) =>
        Review(CreatorOnboardingStatus.Approved, CreatorTaxDocumentRoute.UkSelfBilling) with
        {
            Id = ReviewId,
            ResidenceCountry = residence,
            TaxResidenceCountry = taxResidence
        };

    [TestCase("identity")]
    [TestCase("sales")]
    [TestCase("amount")]
    [TestCase("payee_account")]
    [TestCase("sanctions")]
    [TestCase("tax")]
    [TestCase("rights")]
    public void ApprovalRequiresEveryCheck(string missing)
    {
        var checks = new PayoutChecks(missing != "identity", missing != "sales", missing != "amount",
            missing != "payee_account", missing != "sanctions", missing != "tax", missing != "rights");
        var blockers = CreatorPayoutReview.ApprovalBlockers(checks, Resident("DE", "DE"), "", Now);
        Assert.That(blockers, Has.Count.EqualTo(1));
        Assert.That(blockers[0], Does.StartWith($"`{missing}`"));
        Assert.That(checks.Codes(), Has.Count.EqualTo(6).And.No.Member(missing.Replace('_', '-')));
    }

    [Test]
    public void NoCheckIsListedCompletelyAndAllChecksUseTheLedgerCodes()
    {
        Assert.That(new PayoutChecks().Missing(), Has.Count.EqualTo(7));
        Assert.That(new PayoutChecks().Codes(), Is.Empty);
        Assert.That(AllChecks.Codes(), Is.EqualTo(new[]
            { "identity", "sales", "amount", "payee-account", "sanctions", "tax", "rights" }));
    }

    [TestCase("DE", "DE", false)]
    [TestCase("GB", "GB", true)]
    [TestCase("DE", "AT", true)]
    [TestCase("AT", "DE", true)]
    public void OnlyForeignCreatorsNeedATaxStatement(string residence, string taxResidence, bool needed)
    {
        var without = CreatorPayoutReview.ApprovalBlockers(AllChecks, Resident(residence, taxResidence), " ", Now);
        Assert.That(without, Has.Count.EqualTo(needed ? 1 : 0));
        if (needed)
            Assert.That(without[0], Does.Contain("tax_statement").And.Contain("tax residence")
                .And.Contain("entitlement").And.Contain("business establishment").And.Contain("act as a business"));
        Assert.That(CreatorPayoutReview.ApprovalBlockers(AllChecks, Resident(residence, taxResidence), "mail:1", Now), Is.Empty);
    }

    [Test]
    public void ApprovalNeedsAValidOnboardingReview()
    {
        var expired = Resident("DE", "DE") with { ValidUntilUtc = Now.AddDays(-1) };
        var suspended = Resident("DE", "DE") with { Status = CreatorOnboardingStatus.Suspended };
        Assert.Multiple(() =>
        {
            Assert.That(CreatorPayoutReview.ApprovalBlockers(AllChecks, expired, "", Now).Single(), Does.Contain("expired"));
            Assert.That(CreatorPayoutReview.ApprovalBlockers(AllChecks, suspended, "", Now).Single(), Does.Contain("Suspended"));
            Assert.That(CreatorPayoutReview.ApprovalBlockers(AllChecks, null, "", Now).Single(), Does.Contain("no onboarding review"));
        });
    }

    [Test]
    public void RejectionRequiresANoteAndInputIsBounded()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CreatorPayoutReview.ValidateInput("reject", "", ""), Does.Contain("note"));
            Assert.That(CreatorPayoutReview.ValidateInput("reject", "self purchases", ""), Is.Null);
            Assert.That(CreatorPayoutReview.ValidateInput("approve", "", ""), Is.Null);
            Assert.That(CreatorPayoutReview.ValidateInput("maybe", "x", ""), Is.Not.Null);
            Assert.That(CreatorPayoutReview.ValidateInput("approve", new string('a', 301), ""), Does.Contain("300"));
            Assert.That(CreatorPayoutReview.ValidateInput("approve", "", new string('a', 201)), Does.Contain("200"));
        });
    }

    [Test]
    public void CheckDetailsJsonHasExactlyTheContractKeys()
    {
        using var full = JsonDocument.Parse(CreatorPayoutReview.DetailsJson(
            new("approve", AllChecks, " mail:1 ", " ok "), 5, ReviewId));
        using var rejected = JsonDocument.Parse(CreatorPayoutReview.DetailsJson(new("reject", new(), "", "why"), 5));
        Assert.Multiple(() =>
        {
            Assert.That(full.RootElement.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[]
                { "decision", "reviewerDiscordId", "checks", "onboardingReviewId", "taxStatementReference", "note" }));
            Assert.That(full.RootElement.GetProperty("decision").GetString(), Is.EqualTo("approved"));
            Assert.That(full.RootElement.GetProperty("reviewerDiscordId").GetString(), Is.EqualTo("5"));
            Assert.That(full.RootElement.GetProperty("checks").GetArrayLength(), Is.EqualTo(7));
            Assert.That(full.RootElement.GetProperty("taxStatementReference").GetString(), Is.EqualTo("mail:1"));
            Assert.That(rejected.RootElement.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[]
                { "decision", "reviewerDiscordId", "checks", "note" }));
            Assert.That(rejected.RootElement.GetProperty("decision").GetString(), Is.EqualTo("rejected"));
            Assert.That(rejected.RootElement.GetProperty("checks").GetArrayLength(), Is.Zero);
            Assert.That(CreatorPayoutReview.Reference("SB-1"), Is.EqualTo("discord:payout-review:SB-1"));
            Assert.That(CreatorPayoutReview.RejectionReference("SB-1"), Is.EqualTo("discord:payout-review:SB-1:rejected"));
        });
    }

    [Test]
    public void CompletionNeedsAnApprovalOfThatRequest()
    {
        var request = Req("discord:payout-request:SB-1") with { CreatedAt = Now };
        var otherRequest = Approval(Guid.NewGuid(), Now);
        var approval = Approval(request.Id, Now);
        var (none, error) = Plan([request, otherRequest]);
        var (completion, noError) = Plan([request, otherRequest, approval]);
        Assert.Multiple(() =>
        {
            Assert.That(none, Is.Null);
            Assert.That(error, Is.EqualTo(CreatorPayoutMessages.NotChecked("SB-1")));
            Assert.That(noError, Is.Null);
            Assert.That(completion!.Entry.Kind, Is.EqualTo(5));
            Assert.That(completion.Entry.Reference, Is.EqualTo("discord:payout:SB-1"));
            Assert.That(completion.Entry.RelatedEntryId, Is.EqualTo(request.Id));
            Assert.That(completion.Entry.RemunerationEurCents, Is.EqualTo(-7000));
            Assert.That(completion.Entry.RewardAccountId, Is.EqualTo("a"));
            Assert.That(completion.Entry.DetailsJson, Does.Contain("\"paidOn\":\"2026-10-10\""));
            Assert.That(Plan([]).Error, Does.Contain("No open payout request"));
            Assert.That(Plan([request, approval], "2026-10-11").Error, Does.Contain("future"));
            Assert.That(Plan([request, approval], "2026-10-09").Completion, Is.Null);
        });
    }

    private static (PayoutCompletion? Completion, string? Error) Plan(
        RewardLedgerEntryInfo[] ledger, string paidOn = "") =>
        CreatorPayoutCompletion.Plan(ledger, "a", "", "paypal:TX1", paidOn, Now);

    [Test]
    public void PaymentBeforeTheCheckIsBookedWithAWarning()
    {
        var request = Req("discord:payout-request:SB-1") with { CreatedAt = Now.AddDays(-3) };
        var (completion, _) = Plan([request, Approval(request.Id, Now)], "2026-10-09");
        var balance = new RewardBalanceInfo("a", "EUR", 0, 0, 0, 0, 7000);
        string Reply(DateOnly paid) => CreatorPayoutMessages.PayoutCompleteReply(
            7000, "SB-1", "paypal:TX1", paid, balance, completion!.CheckedOn);
        Assert.Multiple(() =>
        {
            Assert.That(completion, Is.Not.Null);
            Assert.That(Reply(completion!.PaidOn), Does.Contain("payment was made before the recorded check")
                .And.Contain("2026-10-10"));
            Assert.That(Reply(new DateOnly(2026, 10, 10)), Does.Not.Contain("before the recorded check"));
        });
    }

    [Test]
    public void StatusShowsWhetherEachOpenRequestWasChecked()
    {
        var first = Req("discord:payout-request:SB-1");
        var second = Req("discord:payout-request:SB-2");
        // 23:30 UTC is already the next day in Berlin.
        var approval = Approval(first.Id, new DateTime(2026, 10, 10, 23, 30, 0, DateTimeKind.Unspecified));
        var text = CreatorPayoutMessages.StatusReply(
            new("a", "EUR", 0, 14000, 14000, 0, 7000),
            Resident("GB", "GB"), [first, second, approval]);
        Assert.That(text, Does.Contain("`discord:payout-request:SB-1` 70.00 EUR: approved on 2026-10-11. Next: pay if not done yet, then `/creator payout-complete`")
            .And.Contain("`discord:payout-request:SB-2` 70.00 EUR: not checked. Next: check it, then `/creator payout-check`; do not pay yet"));
    }

    [Test]
    public void StatusStopsAnApprovedPayoutOnceTheOnboardingIsNoLongerValid()
    {
        var request = Req("discord:payout-request:SB-1");
        var text = CreatorPayoutMessages.StatusReply(
            new("a", "EUR", 0, 7000, 7000, 0, 7000), null, [request, Approval(request.Id, DateTime.UtcNow)]);
        Assert.That(text, Does.Contain("**Do not pay**").And.Not.Contain("Next: pay"));
    }

    [Test]
    public void PaidOnDefaultsToTodayInBerlin()
    {
        var request = new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
        Assert.Multiple(() =>
        {
            Assert.That(CreatorPayoutReview.ResolvePaidOn("", request, new(2026, 6, 30, 22, 30, 0, DateTimeKind.Utc)),
                Is.EqualTo((new DateOnly(2026, 7, 1), (string?)null)));
            Assert.That(CreatorPayoutReview.ResolvePaidOn("", request, new(2026, 12, 31, 22, 59, 0, DateTimeKind.Utc)).PaidOn,
                Is.EqualTo(new DateOnly(2026, 12, 31)));
            Assert.That(CreatorPayoutReview.ResolvePaidOn("", request, new(2026, 12, 31, 23, 0, 0, DateTimeKind.Utc)).PaidOn,
                Is.EqualTo(new DateOnly(2027, 1, 1)));
        });
    }

    [Test]
    public void PaidOnRejectsInvalidFutureAndTooEarlyDays()
    {
        // Requested on 2026-06-02 in Berlin although UTC still says 06-01.
        var request = new DateTime(2026, 6, 1, 22, 30, 0, DateTimeKind.Unspecified);
        var now = new DateTime(2026, 6, 30, 22, 30, 0, DateTimeKind.Utc);
        string? Error(string value) => CreatorPayoutReview.ResolvePaidOn(value, request, now).Error;
        Assert.Multiple(() =>
        {
            Assert.That(Error("01.07.2026"), Does.Contain("yyyy-MM-dd"));
            Assert.That(Error("2026-02-30"), Does.Contain("yyyy-MM-dd"));
            Assert.That(Error("2026-07-02"), Does.Contain("future"));
            Assert.That(Error("2026-07-01"), Is.Null, "already today in Berlin");
            Assert.That(Error("2026-06-01"), Does.Contain("before"));
            Assert.That(Error(" 2026-06-02 "), Is.Null);
        });
    }

    [Test]
    public void CheckRepliesStateDecisionTimeAndNextStep()
    {
        var result = new RewardGrantResult(new(Guid.NewGuid(), Now), true);
        var approved = CreatorPayoutMessages.Approved("SB-1", 7000, result);
        var rejected = CreatorPayoutMessages.Rejected("SB-1", 7000, result);
        Assert.Multiple(() =>
        {
            Assert.That(approved, Does.Contain("**Approved**").And.Contain("70.00 EUR").And.Contain("SB-1")
                .And.Contain("2026-10-10 14:00").And.Contain("/creator payout-complete"));
            Assert.That(rejected, Does.Contain("**Rejected**").And.Contain("do not pay").And.Contain("**not** messaged"));
            Assert.That(CreatorPayoutMessages.Approved("SB-1", 7000, result with { Created = false }),
                Does.Contain("Already approved"));
        });
    }

    [Test]
    public void ReviewEntriesUseThePayoutTokenAndRejectionsStayReadable()
    {
        var handler = new LedgerStub(System.Net.HttpStatusCode.Unauthorized, "nope");
        var client = Ledger(handler);
        var review = new RewardGrantRequest("discord:payout-review:SB-1", "a", 7, null, 0, null, "r", "{}", Guid.NewGuid());

        var refused = Assert.ThrowsAsync<HttpRequestException>(() => client.RecordPayout(review))!;
        Assert.That(handler.Token, Is.EqualTo(new string('p', 32)));
        Assert.That(CreatorPayoutMessages.CheckRefusedByLedger(refused),
            Does.Contain("nothing was recorded").And.Contain("401").And.Contain("kind 7"));

        var cancel = Assert.ThrowsAsync<HttpRequestException>(() => client.Record(review with { Kind = 6 }))!;
        Assert.That(handler.Token, Is.EqualTo(new string('w', 32)));
        Assert.That(cancel.Message, Does.Contain("nope"));
        Assert.ThrowsAsync<ArgumentException>(() => client.RecordPayout(review with { Kind = 6 }));
    }

    [TestCase(400, true)]
    [TestCase(401, true)]
    [TestCase(500, false)]
    [TestCase(502, false)]
    [TestCase(null, false)]
    public void OnlyARefusalProvesThatNothingWasRecorded(int? status, bool refused)
    {
        var error = new HttpRequestException("x", null, (System.Net.HttpStatusCode?)status);
        Assert.That(CreatorPayoutReview.IsRefusal(error), Is.EqualTo(refused));
    }

    private static readonly string Created =
        $$"""{"entry":{"id":"{{Guid.NewGuid()}}","createdAt":"2026-10-10T12:00:00Z"},"created":true}""";

    private static Task<string> Decide(
        LedgerStub handler, string decision, OpenPayout payout, PayoutChecks checks,
        params RewardLedgerEntryInfo[] ledger) =>
        CreatorPayoutCheckFlow.Decide(Ledger(handler), payout,
            new(decision, checks, "", decision == "reject" ? "self purchases" : ""), 5,
            ledger, () => Task.FromResult<CreatorReview?>(Resident("DE", "DE") with { ValidUntilUtc = null }));

    private static OpenPayout Payout() => new("a", Req("discord:payout-request:SB-1"), "SB-1");

    [TestCase("approve", 7, 'p', "discord:payout-review:SB-1")]
    [TestCase("reject", 6, 'w', "discord:payout-review:SB-1:rejected")]
    public async Task DecisionsAreRecordedWithTheRightKindTokenAndRequest(
        string decision, int kind, char token, string reference)
    {
        var handler = new LedgerStub(System.Net.HttpStatusCode.OK, Created);
        var payout = Payout();

        var reply = await Decide(handler, decision, payout, decision == "approve" ? AllChecks : new());

        Assert.That(handler.Body, Is.Not.Null, reply);
        using var sent = JsonDocument.Parse(handler.Body!);
        var root = sent.RootElement;
        Assert.Multiple(() =>
        {
            Assert.That(handler.Token, Is.EqualTo(new string(token, 32)));
            Assert.That(root.GetProperty("kind").GetInt32(), Is.EqualTo(kind));
            Assert.That(root.GetProperty("reference").GetString(), Is.EqualTo(reference));
            Assert.That(root.GetProperty("relatedEntryId").GetGuid(), Is.EqualTo(payout.Request.Id));
            Assert.That(root.GetProperty("remunerationEurCents").GetInt64(), Is.Zero);
            Assert.That(root.GetProperty("rewardAccountId").GetString(), Is.EqualTo("a"));
            Assert.That(reply, Does.Contain(decision == "approve" ? "**Approved**" : "**Rejected**").And.Contain("70.00 EUR"));
            if (decision == "reject")
                Assert.That(reply, Does.Contain("only if no money was sent yet"));
            else
            {
                using var details = JsonDocument.Parse(root.GetProperty("detailsJson").GetString()!);
                Assert.That(details.RootElement.GetProperty("onboardingReviewId").GetGuid(), Is.EqualTo(ReviewId));
            }
        });
    }

    [Test]
    public async Task ApprovingAgainChecksTheCurrentInputAndOnboarding()
    {
        var handler = new LedgerStub(System.Net.HttpStatusCode.OK, Created);
        var payout = Payout();
        var approval = Approval(payout.Request.Id, Now);

        var blocked = await Decide(handler, "approve", payout, AllChecks with { Sales = false }, approval);
        var fine = await Decide(handler, "approve", payout, AllChecks, approval);
        var fresh = await Decide(handler, "approve", payout, AllChecks with { Sales = false });

        Assert.Multiple(() =>
        {
            Assert.That(blocked, Does.Contain("approved earlier").And.Contain("`sales`")
                .And.Contain("Do not pay").And.Contain("reject"));
            Assert.That(fine, Does.Contain("Already approved").And.Contain("only if no money was sent yet"));
            Assert.That(fresh, Does.StartWith("Not approved"));
            Assert.That(handler.Body, Is.Null, "none of these may write to the ledger");
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ChangedOrMissingOnboardingIdRequiresANewRequest(bool missing)
    {
        var handler = new LedgerStub(System.Net.HttpStatusCode.OK, Created);
        var payout = Payout();
        var approval = Approval(payout.Request.Id, Now) with
        {
            DetailsJson = missing ? "{}" : JsonSerializer.Serialize(new { onboardingReviewId = Guid.NewGuid() })
        };
        var status = CreatorPayoutMessages.StatusReply(new("a", "EUR", 0, 7000, 7000, 0, 7000),
            Resident("DE", "DE"), [payout.Request, approval]);
        var retry = await Decide(handler, "approve", payout, AllChecks, approval);
        Assert.That(status, Does.Contain("new request").And.Not.Contain("Next: pay"));
        Assert.That(retry, Does.Contain("new request").And.Not.Contain("Next step: pay"));
        Assert.That(handler.Body, Is.Null);
    }

    [TestCase("")]
    [TestCase("file:1")]
    public async Task WithholdingStopsApproval(string statement)
    {
        var handler = new LedgerStub(System.Net.HttpStatusCode.OK, Created);
        var review = Resident("DE", "NC") with
        {
            SellerType = CreatorSellerType.Individual, TaxDocumentRoute = CreatorTaxDocumentRoute.Statement
        };
        var reply = await CreatorPayoutCheckFlow.Decide(Ledger(handler), Payout(),
            new("approve", AllChecks, statement, ""), 5, [], () => Task.FromResult<CreatorReview?>(review));
        Assert.That(reply, Does.Contain("withholding").And.Not.Contain("tax_statement").And.Not.Contain("Next step: pay"));
        Assert.That(handler.Body, Is.Null);
        // payout-request uses the same check, for the reviewer and for the creator
        Assert.That(CreatorPayoutDocumentService.ValidateOnboarding(review, DateTime.UtcNow), Does.Contain("withholding"));
        Assert.That(CreatorPayoutDocumentService.ValidateOnboarding(review, DateTime.UtcNow, friendly: true), Does.Contain("contact support"));
    }

    [Test]
    public void StatusWithManyOpenRequestsFitsIntoOneMessage()
    {
        var open = Enumerable.Range(1, 30).Select(i => new RewardLedgerEntryInfo(
            Guid.NewGuid(), $"discord:payout-request:SB-2026-{i:0000}", 4, 7000, "r", DateTime.UtcNow)).ToList();
        var status = CreatorPayoutMessages.StatusReply(new("a", "EUR", 0, 0, 210_000, 0, 7000), Resident("DE", "DE"), open);
        Assert.That(status.Length, Is.LessThan(2000));
        Assert.That(status, Does.Contain("SB-2026-0005").And.Contain("25 newer requests"));
    }

    private static RewardLedgerEntryInfo Cancelled(RewardLedgerEntryInfo request) =>
        new(Guid.NewGuid(), "c", 6, 0, "r", DateTime.UtcNow, request.Id);

    [Test]
    public void InvoiceNumberGetsASuffixOnlyAfterRejections()
    {
        const string day = "SB-20261010-ABCDEF";
        var first = Req($"discord:payout-request:{day}");
        var second = Req($"discord:payout-request:{day}-2");
        var third = Req($"discord:payout-request:{day}-3");
        var paid = new RewardLedgerEntryInfo(Guid.NewGuid(), "p", 5, -7000, "r", DateTime.UtcNow, first.Id);
        (string?, string?) Choose(params RewardLedgerEntryInfo[] ledger) =>
            CreatorPayoutDocumentService.ChooseInvoiceNumber(ledger, day);
        Assert.Multiple(() =>
        {
            Assert.That(Choose(), Is.EqualTo((day, (string?)null)));
            Assert.That(Choose(first), Is.EqualTo(((string?)null, day)), "still open");
            Assert.That(Choose(first, paid), Is.EqualTo(((string?)null, day)), "paid");
            Assert.That(Choose(first, Cancelled(first)), Is.EqualTo(($"{day}-2", (string?)null)));
            Assert.That(Choose(first, Cancelled(first), second, Cancelled(second)),
                Is.EqualTo(($"{day}-3", (string?)null)));
            Assert.That(Choose(first, Cancelled(first), second, Cancelled(second), third),
                Is.EqualTo(((string?)null, $"{day}-3")));
            Assert.That(CreatorPayoutDocumentService.ValidateInvoiceNumber($"{day}-3"), Is.Null);
        });
        var longest = new string('A', 39);
        var full = Req($"discord:payout-request:{longest}");
        Assert.That(CreatorPayoutDocumentService.ChooseInvoiceNumber([full, Cancelled(full)], longest),
            Is.EqualTo(((string?)null, longest)), "a suffix would exceed 40 characters");
    }

    [Test]
    public async Task PayoutReviewerCommandsRefuseEveryoneElse()
    {
        var commands = typeof(CreatorReviewCommands).GetMethods()
            .Where(method => method.GetCustomAttribute<SlashCommandAttribute>()?.Name is { } name
                && name.StartsWith("payout-") && name is not ("payout-request" or "payout-help"))
            .ToList();
        Assert.That(commands.Select(method => method.Name),
            Is.EquivalentTo(new[] { "PayoutStatus", "PayoutCheck", "PayoutComplete" }));
        foreach (var command in commands)
        {
            var calls = new List<(string Method, object?[] Args)>();
            var module = new CreatorReviewCommands(null!, null!, null!, null!, null!,
                NullLogger<CreatorReviewCommands>.Instance);
            ((IInteractionModuleBase)module).SetContext(StrangerContext(calls));
            var args = command.GetParameters().Select(parameter => parameter.HasDefaultValue
                ? parameter.DefaultValue
                : parameter.ParameterType == typeof(IUser) ? Proxy.Of<IUser>((_, _) => 42UL) : "approve").ToArray();

            await (Task)command.Invoke(module, args)!;

            Assert.That(calls.Select(call => call.Method), Is.EqualTo(new[] { "RespondAsync" }), command.Name);
            Assert.That(calls[0].Args[0] as string, Does.Contain("not allowed"), command.Name);
        }
    }

    private static IInteractionContext StrangerContext(List<(string, object?[])> calls)
    {
        var user = Proxy.Of<IUser>((_, _) => 1UL);
        var interaction = Proxy.Of<IDiscordInteraction>((method, args) =>
        {
            calls.Add((method, args));
            return Task.CompletedTask;
        });
        return Proxy.Of<IInteractionContext>((method, _) => method == "get_User" ? user : interaction);
    }

    public class Proxy : DispatchProxy
    {
        private Func<string, object?[], object?> handle = null!;

        public static T Of<T>(Func<string, object?[], object?> handle) where T : class
        {
            var proxy = Create<T, Proxy>();
            ((Proxy)(object)proxy).handle = handle;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => handle(method!.Name, args ?? []);
    }

    private static async Task<ModuleInfo> LoadCreatorModule(InteractionService interactions)
    {
        using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton((Persistence)RuntimeHelpers.GetUninitializedObject(typeof(Persistence)))
            .AddSingleton((DiscordHandler)RuntimeHelpers.GetUninitializedObject(typeof(DiscordHandler)))
            .AddSingleton<IConnectApi>((ConnectApi)RuntimeHelpers.GetUninitializedObject(typeof(ConnectApi)))
            .AddSingleton((CreatorOnboardingClient)RuntimeHelpers.GetUninitializedObject(typeof(CreatorOnboardingClient)))
            .AddSingleton((RewardLedgerClient)RuntimeHelpers.GetUninitializedObject(typeof(RewardLedgerClient)))
            .BuildServiceProvider();
        return await interactions.AddModuleAsync<CreatorReviewCommands>(services);
    }

    [Test]
    public async Task CreatorCommandGroupFitsDiscordsSizeLimit()
    {
        using var interactions = new InteractionService(new DiscordRestClient());
        var module = await LoadCreatorModule(interactions);

        var size = module.SlashGroupName.Length + module.Description.Length
            + module.SlashCommands.Sum(command => command.Name.Length + command.Description.Length
                + command.Parameters.Sum(ParameterSize));

        TestContext.Out.WriteLine($"/creator command size: {size}");
        Assert.That(size, Is.LessThan(4000));
    }

    [Test]
    public async Task PayoutCommandsExplainThemselves()
    {
        using var interactions = new InteractionService(new DiscordRestClient());
        var module = await LoadCreatorModule(interactions);
        var commands = module.SlashCommands.ToDictionary(command => command.Name);
        var options = commands["payout-check"].Parameters.ToDictionary(item => item.Name, item => item.Description);
        var texts = module.SlashCommands.SelectMany(command =>
            command.Parameters.Select(item => item.Description).Append(command.Description));
        Assert.Multiple(() =>
        {
            Assert.That(commands, Does.ContainKey("payout-help"));
            Assert.That(commands["payout-check"].Description, Does.Contain("/creator payout-help"));
            Assert.That(commands["payout-complete"].Description, Does.Contain("payout-check"));
            Assert.That(options["sales"], Is.EqualTo("True: " + CreatorPayoutReview.SalesCheck));
            Assert.That(options["payee_account"], Is.EqualTo("True: " + CreatorPayoutReview.PayeeAccountCheck));
            Assert.That(texts, Has.All.Length.LessThanOrEqualTo(100), "Discord refuses longer descriptions");
        });
    }

    [Test]
    public void ReviewerHelpListsEveryCheckAndStepInOrder()
    {
        var text = CreatorPayoutHelp.ForReviewer();
        var steps = new[] { "/creator payout-request", "/creator payout-check", "Only after the bot replied **Approved**: send the money", "/creator payout-complete" };
        Assert.Multiple(() =>
        {
            Assert.That(steps.Select(step => text.IndexOf(step, StringComparison.Ordinal)), Is.Ordered.And.All.GreaterThan(0));
            Assert.That(text, Does.Contain("`invoice_number`"));
            foreach (var check in new PayoutChecks().Missing())
                Assert.That(text, Does.Contain($"\n- {check}"));
            Assert.That(text, Has.Length.LessThanOrEqualTo(CreatorPayoutHelp.MaxMessageLength));
        });
    }

    [Test]
    public void CreatorHelpShowsNoReviewerCommands()
    {
        var text = CreatorPayoutHelp.ForCreator();
        Assert.That(text, Does.Contain("/creator payout-request")
            .And.Not.Contain("payout-check").And.Not.Contain("payout-complete").And.Not.Contain("payout-status"));
    }

    [Test]
    public async Task StrangersGetTheCreatorHelpOnly()
    {
        var calls = new List<(string Method, object?[] Args)>();
        var module = new CreatorReviewCommands(null!, null!, null!, null!, null!,
            NullLogger<CreatorReviewCommands>.Instance);
        ((IInteractionModuleBase)module).SetContext(StrangerContext(calls));

        await module.PayoutHelp();

        Assert.That(calls.Single().Args[0], Is.EqualTo(CreatorPayoutHelp.ForCreator()));
    }

    private static int ParameterSize(SlashCommandParameterInfo parameter)
    {
        var type = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
        // Enum parameters are registered with one choice per name, used as name and value.
        var enumChoices = type.IsEnum ? Enum.GetNames(type).Sum(name => 2 * name.Length) : 0;
        return parameter.Name.Length + parameter.Description.Length + enumChoices
            + parameter.Choices.Sum(choice => choice.Name.Length + choice.Value.ToString()!.Length);
    }

    private static RewardLedgerEntryInfo Approval(Guid requestId, DateTime at) =>
        new(Guid.NewGuid(), "discord:payout-review:SB-1", 7, 0, "r", at, requestId,
            JsonSerializer.Serialize(new { onboardingReviewId = ReviewId }));

    private static RewardLedgerClient Ledger(HttpMessageHandler handler) => new(
        new HttpClient(handler),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["REFERRAL_BASE_URL"] = "http://ledger.invalid",
            ["REWARDS:PAYOUT_TOKEN"] = new string('p', 32),
            ["REWARDS:WRITE_TOKEN"] = new string('w', 32)
        }).Build());

    private sealed class LedgerStub(System.Net.HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? Token { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Token = request.Headers.Authorization?.Parameter;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
            };
        }
    }
}
