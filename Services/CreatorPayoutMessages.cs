using System.Globalization;

namespace Coflnet.Discord;

/// <summary>Pure formatting and encoding helpers for the creator payout commands.</summary>
public static class CreatorPayoutMessages
{
    private const string ModalPrefix = "creator-payout";

    public static string Eur(long cents) =>
        string.Create(CultureInfo.InvariantCulture, $"{cents / 100m:F2}");

    /// <summary>Custom id carrying user, invoice number and optional amount; well below the 100 char limit.</summary>
    public const string GenerateMarker = "-";

    /// <summary>A null invoice number is encoded as the marker: the handler derives it from the resolved account.</summary>
    public static string EncodeModalId(ulong userId, string? invoiceNumber, long? cents) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{ModalPrefix}:{userId}:{invoiceNumber ?? GenerateMarker}:{(cents == null ? "-" : cents.Value.ToString(CultureInfo.InvariantCulture))}");

    public static bool TryDecodeModalId(
        string userIdText,
        string invoiceNumber,
        string amountText,
        out ulong userId,
        out long? cents,
        out string? decodedInvoiceNumber)
    {
        cents = null;
        userId = 0;
        decodedInvoiceNumber = invoiceNumber == GenerateMarker ? null : invoiceNumber;
        if (!ulong.TryParse(userIdText, NumberStyles.None, CultureInfo.InvariantCulture, out userId)
            || userId == 0
            || decodedInvoiceNumber != null
                && CreatorPayoutDocumentService.ValidateInvoiceNumber(decodedInvoiceNumber) != null)
            return false;
        if (amountText == "-")
            return true;
        if (!long.TryParse(amountText, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            || parsed <= 0)
            return false;
        cents = parsed;
        return true;
    }

    public static string PayoutRequestReply(
        long cents,
        string creatorName,
        IEnumerable<string> bankLines,
        string invoiceNumber,
        string accountId,
        string ledgerReference,
        string sha256,
        long remainingAvailableCents,
        bool alreadyExisted = false,
        string? requestedBy = null,
        PayoutRoute? route = null) =>
        $"""
        Payout request, not checked yet: **{Eur(cents)} EUR** for {Safe(creatorName)}
        Invoice number: `{invoiceNumber}`
        ```
        {string.Join("\n", bankLines.Select(Safe))}
        ```
        Document: {(route ?? PayoutRoute.UkSelfBilling).DocumentKind} (route {(route ?? PayoutRoute.UkSelfBilling).Route})
        Account: `{accountId}`
        Ledger reference: `{ledgerReference}`{(alreadyExisted ? " (already existed)" : "")}
        PDF sha256: `{sha256}`
        Remaining available balance: **{Eur(remainingAvailableCents)} EUR**{(requestedBy == null ? "" : $"\nRequested by: {requestedBy}")}
        **Do not pay yet.** Check the request first and record it with `/creator payout-check`. Pay only after approval, then run `/creator payout-complete`. All steps: `/creator payout-help`.
        """;

    public static string RequestedBy(ulong requesterId, ulong targetId) =>
        requesterId == targetId
            ? $"<@{targetId}> (`{targetId}`)"
            : $"reviewer <@{requesterId}> on behalf of <@{targetId}> (`{targetId}`)";

    /// <summary>What the creator sees: no booking data, hash or ledger reference.</summary>
    public static string CreatorConfirmation(long cents, string invoiceNumber, bool teamNotified = true, PayoutRoute? route = null) =>
        $"""
        Your payout request for **{Eur(cents)} EUR** is booked and the amount is reserved (invoice `{invoiceNumber}`). It will be reviewed and paid to the bank details you entered. {(route ?? PayoutRoute.UkSelfBilling).AttachedSentence}
        {(route ?? PayoutRoute.UkSelfBilling).AcceptanceSentence}{(teamNotified ? "" : $"\nWe could not notify the team automatically. Please contact support and quote invoice `{invoiceNumber}`.")}
        """;

    public static string PayoutCompleteReply(
        long paidCents,
        string invoiceNumber,
        string paymentReference,
        DateOnly paidOn,
        RewardBalanceInfo balance,
        DateOnly? checkedOn = null) =>
        $"""
        Booked as paid: **{Eur(paidCents)} EUR** for invoice `{invoiceNumber}`
        Payment reference: `{paymentReference.Trim()}`
        Paid on: {CreatorPayoutReview.Day(paidOn)}{PaidBeforeCheck(paidOn, checkedOn)}
        New balance: outstanding {Eur(balance.OutstandingEurCents)} EUR, reserved {Eur(balance.ReservedEurCents)} EUR, available {Eur(balance.AvailableEurCents)} EUR
        """;

    public static string AlreadyFiled(string invoiceNumber, bool byReviewer) => byReviewer
        ? $"A payout request for invoice `{invoiceNumber}` already exists in the ledger. Nothing new was booked and no document is attached, "
            + "because a regenerated PDF would not match the stored evidence hash. Use a new invoice number (cancel the existing request first if it should not be paid)."
        : $"A payout request was already filed today (invoice `{invoiceNumber}`). Nothing new was booked. Please contact support if it needs changing.";

    public const string CheckOutcomeUnknown =
        "The payout check could not be completed. Run `/creator payout-status` to see whether it was recorded before you pay anything.";

    public static string Approved(string invoiceNumber, long cents, RewardGrantResult result) =>
        $"""
        {(result.Created ? "**Approved**" : "**Already approved**, nothing new was recorded")}: **{Eur(cents)} EUR** for invoice `{invoiceNumber}`
        Recorded: {Time(result.Entry.CreatedAt)}
        Next step: pay the creator, then run `/creator payout-complete`.
        """;

    public static string AlreadyApproved(string invoiceNumber, long cents, DateTime approvedAt) =>
        $"""
        **Already approved**, nothing new was recorded: **{Eur(cents)} EUR** for invoice `{invoiceNumber}`
        Recorded: {Time(approvedAt)}
        Next step: pay the creator if not done yet, then run `/creator payout-complete`. To stop the payout use decision `reject`, only if no money was sent yet.
        """;

    public static string Rejected(string invoiceNumber, long cents, RewardGrantResult result) =>
        $"""
        {(result.Created ? "**Rejected**" : "**Already rejected**, nothing new was recorded")}: **{Eur(cents)} EUR** for invoice `{invoiceNumber}`
        Recorded: {Time(result.Entry.CreatedAt)}
        Next step: do not pay. A rejection is right only if no money was sent yet. The reserved amount is available again. The creator was **not** messaged, tell them yourself.
        """;

    public static string ApprovalRefused(IEnumerable<string> blockers) =>
        $"Not approved, nothing was recorded. Missing or failed:\n- {string.Join("\n- ", blockers)}";

    public static string ApprovedButNowBlocked(string invoiceNumber, DateTime approvedAt, IEnumerable<string> blockers) =>
        $"Invoice `{invoiceNumber}` was approved earlier ({Time(approvedAt)}), but now:\n- {string.Join("\n- ", blockers)}\n"
        + "**Do not pay.** If no money was sent yet, use decision `reject` instead.";

    public static string CheckRefusedByLedger(HttpRequestException error) =>
        $"The ledger rejected the approval, nothing was recorded, do not pay: {error.Message}\n"
        + "If the ledger service does not support payout reviews (kind 7) yet, update it first.";

    public static string NotChecked(string invoiceNumber) =>
        $"Invoice `{invoiceNumber}` has no recorded approval, nothing was booked. Check the request and run `/creator payout-check` first.";

    private static string PaidBeforeCheck(DateOnly paidOn, DateOnly? checkedOn) =>
        checkedOn == null || paidOn >= checkedOn
            ? ""
            : $"\n**Warning: the payment was made before the recorded check** (checked on {CreatorPayoutReview.Day(checkedOn.Value)}).";

    private static string Time(DateTime recordedAt) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{CreatorPayoutReview.BerlinTime(recordedAt):yyyy-MM-dd HH:mm} (Europe/Berlin)");

    private static string CheckState(IEnumerable<RewardLedgerEntryInfo> ledger, Guid requestId)
    {
        var approval = CreatorPayoutReview.FindApproval(ledger, requestId);
        return approval == null
            ? "not checked"
            : $"approved on {CreatorPayoutReview.Day(CreatorPayoutReview.BerlinDay(approval.CreatedAt))}";
    }

    private static string NextStep(
        IEnumerable<RewardLedgerEntryInfo> ledger, Guid requestId, CreatorReview? review)
    {
        var approval = CreatorPayoutReview.FindApproval(ledger, requestId);
        if (approval == null)
            return "Next: check it, then `/creator payout-check`; do not pay yet";
        return CreatorPayoutReview.PaymentBlocker(review, DateTime.UtcNow, approval) is { } invalid
            ? $"**Do not pay**: {invalid}"
            : "Next: pay if not done yet, then `/creator payout-complete`";
    }

    public static IReadOnlyList<RewardLedgerEntryInfo> OpenRequests(
        IEnumerable<RewardLedgerEntryInfo> ledger)
    {
        var entries = ledger.ToList();
        return entries.Where(item => item.Kind == 4
                && !entries.Any(other => other.RelatedEntryId == item.Id && other.Kind is 5 or 6))
            .ToList();
    }

    private const int MaxListedRequests = 5;

    public static string StatusReply(
        RewardBalanceInfo balance,
        CreatorReview? review,
        IEnumerable<RewardLedgerEntryInfo> ledger)
    {
        var reached = balance.AvailableEurCents >= balance.PayoutThresholdEurCents;
        var payable = reached
            ? $"**{Eur(balance.AvailableEurCents)} EUR** payable now"
            : $"0.00 EUR payable, {Eur(balance.PayoutThresholdEurCents - balance.AvailableEurCents)} EUR missing";
        var route = review == null
            ? "no onboarding review"
            : $"{review.TaxDocumentRoute}, country {review.ResidenceCountry} ({review.Status})";
        var entries = ledger.ToList();
        var open = OpenRequests(entries);
        var openText = open.Count == 0
            ? "none"
            : "\n" + string.Join("\n", open.Take(MaxListedRequests).Select(item =>
                $"- `{item.Reference}` {Eur(item.RemunerationEurCents)} EUR: {CheckState(entries, item.Id)}. {NextStep(entries, item.Id, review)}"))
                + (open.Count > MaxListedRequests ? $"\n{open.Count - MaxListedRequests} newer requests not shown, complete these first" : "");
        return $"""
            **Creator payout status (EUR)**
            Pending: **{Eur(balance.PendingEurCents)}**
            Outstanding: **{Eur(balance.OutstandingEurCents)}**
            Reserved for payout: **{Eur(balance.ReservedEurCents)}**
            Available: **{Eur(balance.AvailableEurCents)}**
            Payout threshold: **{Eur(balance.PayoutThresholdEurCents)}** ({(reached ? "reached" : "not reached")})
            Amount payable: {payable}
            Tax document route: {route}
            Open payout requests: {openText}
            """;
    }

    private static string Safe(string value) => value.Replace("```", "'''");
}
