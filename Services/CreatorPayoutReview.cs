using System.Globalization;
using System.Text.Json;

namespace Coflnet.Discord;

/// <summary>The reviewer's answers to the seven manual checks.</summary>
public sealed record PayoutChecks(
    bool Identity = false,
    bool Sales = false,
    bool Amount = false,
    bool PayeeAccount = false,
    bool Sanctions = false,
    bool Tax = false,
    bool Rights = false)
{
    private IEnumerable<(string Code, string Option, string Meaning, bool Done)> All() =>
    [
        ("identity", "identity", CreatorPayoutReview.IdentityCheck, Identity),
        ("sales", "sales", CreatorPayoutReview.SalesCheck, Sales),
        ("amount", "amount", CreatorPayoutReview.AmountCheck, Amount),
        ("payee-account", "payee_account", CreatorPayoutReview.PayeeAccountCheck, PayeeAccount),
        ("sanctions", "sanctions", CreatorPayoutReview.SanctionsCheck, Sanctions),
        ("tax", "tax", CreatorPayoutReview.TaxCheck, Tax),
        ("rights", "rights", CreatorPayoutReview.RightsCheck, Rights)
    ];

    /// <summary>Ledger codes of the checks that were confirmed.</summary>
    public IReadOnlyList<string> Codes() =>
        All().Where(item => item.Done).Select(item => item.Code).ToList();

    public IReadOnlyList<string> Missing() =>
        All().Where(item => !item.Done).Select(item => $"`{item.Option}`: {item.Meaning}").ToList();
}

/// <summary>
/// Pure rules for the manual check recorded before a creator payout: validation, ledger values and payment day.
/// </summary>
public static class CreatorPayoutReview
{
    public const int PayoutReviewKind = 7;
    public const int CancellationKind = 6;
    public const string Approve = "approve";
    public const string Reject = "reject";
    public const int MaxNoteLength = 300;
    public const int MaxTaxStatementLength = 200;

    /// <summary>Prefix of the option texts, so Discord shows what `True` confirms.</summary>
    public const string TrueIf = "True: ";

    public const string IdentityCheck = "Name matches the verified creator, approval still valid";
    public const string SalesCheck = "Genuine: no self-purchases, linked accounts, open refunds or chargebacks";
    public const string AmountCheck = "Amount matches the ledger";
    public const string PayeeAccountCheck = "Bank/PayPal account belongs to the creator";
    public const string SanctionsCheck = "Sanctions list checked, no hit";
    public const string TaxCheck = "Tax residence, document route and yearly total checked";
    public const string RightsCheck = "No open rights or rule violation on the configs";

    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    public static string Reference(string invoiceNumber) => $"discord:payout-review:{invoiceNumber}";

    public static string RejectionReference(string invoiceNumber) => $"{Reference(invoiceNumber)}:rejected";

    /// <summary>
    /// Only a 4xx answer proves that nothing was written; after a server or network error the outcome is unknown.
    /// </summary>
    public static bool IsRefusal(HttpRequestException error) => (int?)error.StatusCode is >= 400 and < 500;

    /// <summary>Errors in the command input that need no lookup; null when usable.</summary>
    public static string? ValidateInput(string decision, string note, string taxStatement)
    {
        if (decision is not (Approve or Reject))
            return "decision must be `approve` or `reject`.";
        if (note.Length > MaxNoteLength)
            return $"note may have at most {MaxNoteLength} characters.";
        if (taxStatement.Length > MaxTaxStatementLength)
            return $"tax_statement is a reference of at most {MaxTaxStatementLength} characters, not the statement itself.";
        return decision == Reject && note.Length == 0
            ? "A rejection needs a `note` with the reason (no personal data). Nothing was recorded."
            : null;
    }

    public static bool NeedsTaxStatement(CreatorReview review) =>
        !IsGermany(review.TaxResidenceCountry) || !IsGermany(review.ResidenceCountry);

    /// <summary>Everything that still prevents an approval; empty when it can be recorded.</summary>
    public static IReadOnlyList<string> ApprovalBlockers(
        PayoutChecks checks,
        CreatorReview? review,
        string taxStatement,
        DateTime utcNow,
        RewardLedgerEntryInfo? approval = null)
    {
        var blockers = checks.Missing().ToList();
        if (PaymentBlocker(review, utcNow, approval) is { } invalid)
            blockers.Add($"onboarding review: {invalid}");
        else if (review != null && NeedsTaxStatement(review) && string.IsNullOrWhiteSpace(taxStatement))
            blockers.Add("`tax_statement`: the creator is not resident in DE. Give the reference to their written "
                + "statement covering tax residence, entitlement to the fees, no German business establishment, "
                + "and whether they act as a business");
        return blockers;
    }

    public static string? PaymentBlocker(CreatorReview? review, DateTime utcNow, RewardLedgerEntryInfo? approval)
    {
        if (approval != null)
        {
            using var details = JsonDocument.Parse(approval.DetailsJson ?? "{}");
            if (!details.RootElement.TryGetProperty("onboardingReviewId", out var id)
                || id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var recorded) || recorded != review?.Id)
                return "The approval does not match the latest onboarding review. A new request is needed.";
        }
        if (review?.TaxResidenceCountry == "NC")
            return "Tax withholding is required. The bot cannot record deductions.";
        return CreatorPayoutDocumentService.ValidateOnboarding(review, utcNow);
    }

    /// <summary>The DetailsJson of an approval or rejection; empty optional values are left out.</summary>
    public static string DetailsJson(PayoutCheckInput input, ulong reviewerId, Guid? onboardingReviewId = null)
    {
        var details = new Dictionary<string, object>
        {
            ["decision"] = input.Decision == Approve ? "approved" : "rejected",
            ["reviewerDiscordId"] = reviewerId.ToString(CultureInfo.InvariantCulture),
            ["checks"] = input.Checks.Codes()
        };
        if (onboardingReviewId != null)
            details["onboardingReviewId"] = onboardingReviewId;
        if (!string.IsNullOrWhiteSpace(input.TaxStatement))
            details["taxStatementReference"] = input.TaxStatement.Trim();
        if (!string.IsNullOrWhiteSpace(input.Note))
            details["note"] = input.Note.Trim();
        return JsonSerializer.Serialize(details);
    }

    public static RewardLedgerEntryInfo? FindApproval(
        IEnumerable<RewardLedgerEntryInfo> ledger,
        Guid requestId) =>
        ledger.FirstOrDefault(item => item.Kind == PayoutReviewKind && item.RelatedEntryId == requestId);

    /// <summary>The ledger stores UTC; a timestamp without zone information is UTC as well.</summary>
    public static DateTime BerlinTime(DateTime timestamp)
    {
        var utc = timestamp.Kind == DateTimeKind.Local
            ? timestamp.ToUniversalTime()
            : DateTime.SpecifyKind(timestamp, DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeFromUtc(utc, Berlin);
    }

    public static DateOnly BerlinDay(DateTime timestamp) => DateOnly.FromDateTime(BerlinTime(timestamp));

    public static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The day the money was sent: the given one or today, both in Europe/Berlin.</summary>
    public static (DateOnly PaidOn, string? Error) ResolvePaidOn(
        string value,
        DateTime requestCreatedAt,
        DateTime utcNow)
    {
        var today = BerlinDay(utcNow);
        if (string.IsNullOrWhiteSpace(value))
            return (today, null);
        if (!DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var day))
            return (default, "paid_on must be a date like `2026-01-31` (yyyy-MM-dd).");
        if (day > today)
            return (default, $"paid_on {Day(day)} is in the future (today is {Day(today)} in Europe/Berlin).");
        var requested = BerlinDay(requestCreatedAt);
        return day < requested
            ? (default, $"paid_on {Day(day)} is before the payout was requested ({Day(requested)}).")
            : (day, null);
    }

    private static bool IsGermany(string? country) =>
        string.Equals(country?.Trim(), "DE", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A payout that may be booked as paid.</summary>
public sealed record PayoutCompletion(
    string InvoiceNumber, DateOnly PaidOn, DateOnly CheckedOn, RewardGrantRequest Entry);

public static class CreatorPayoutCompletion
{
    /// <summary>Selects the open request, requires its approval and a plausible payment day.</summary>
    public static (PayoutCompletion? Completion, string? Error) Plan(
        IReadOnlyList<RewardLedgerEntryInfo> ledger,
        string accountId,
        string invoiceNumber,
        string paymentReference,
        string paidOn,
        DateTime utcNow)
    {
        var (request, selected, notFound) = CreatorPayoutDocumentService.SelectOpenRequest(ledger, invoiceNumber);
        if (request == null)
            return (null, notFound);
        var approval = CreatorPayoutReview.FindApproval(ledger, request.Id);
        if (approval == null)
            return (null, CreatorPayoutMessages.NotChecked(selected!));
        var (day, dayError) = CreatorPayoutReview.ResolvePaidOn(paidOn, request.CreatedAt, utcNow);
        if (dayError != null)
            return (null, dayError);
        var entry = new RewardGrantRequest(
            CreatorPayoutDocumentService.PayoutReference(selected!),
            accountId, 5, null, -request.RemunerationEurCents, null,
            $"Creator payout paid, document {selected}",
            CreatorPayoutDocumentService.BuildPayoutDetailsJson(paymentReference, day),
            request.Id);
        return (new(selected!, day, CreatorPayoutReview.BerlinDay(approval.CreatedAt), entry), null);
    }
}
