namespace Coflnet.Discord;

/// <summary>What the reviewer entered in `/creator payout-check`.</summary>
public sealed record PayoutCheckInput(
    string Decision, PayoutChecks Checks, string TaxStatement, string Note, string InvoiceNumber);

/// <summary>The open payout request a check applies to.</summary>
public sealed record OpenPayout(string AccountId, RewardLedgerEntryInfo Request, string InvoiceNumber);

/// <summary>Records the reviewer's decision in the ledger and returns the reply. No Discord.</summary>
public static class CreatorPayoutCheckFlow
{
    public static async Task<string> Decide(
        RewardLedgerClient rewards,
        OpenPayout payout,
        PayoutCheckInput input,
        ulong reviewerId,
        IReadOnlyList<RewardLedgerEntryInfo> ledger,
        Func<Task<CreatorReview?>> review) =>
        input.Decision == CreatorPayoutReview.Reject
            ? await Reject(rewards, payout, input, reviewerId)
            : await Approve(rewards, payout, input, reviewerId, ledger, await review());

    private static async Task<string> Approve(
        RewardLedgerClient rewards,
        OpenPayout payout,
        PayoutCheckInput input,
        ulong reviewerId,
        IReadOnlyList<RewardLedgerEntryInfo> ledger,
        CreatorReview? review)
    {
        var existing = CreatorPayoutReview.FindApproval(ledger, payout.Request.Id);
        var blockers = CreatorPayoutReview.ApprovalBlockers(input.Checks, review, input.TaxStatement, DateTime.UtcNow);
        var cents = payout.Request.RemunerationEurCents;
        if (blockers.Count > 0)
            return existing == null
                ? CreatorPayoutMessages.ApprovalRefused(blockers)
                : CreatorPayoutMessages.ApprovedButNowBlocked(payout.InvoiceNumber, existing.CreatedAt, blockers);
        if (existing != null)
            return CreatorPayoutMessages.AlreadyApproved(payout.InvoiceNumber, cents, existing.CreatedAt);
        try
        {
            var result = await rewards.RecordPayout(new RewardGrantRequest(
                CreatorPayoutReview.Reference(payout.InvoiceNumber),
                payout.AccountId, CreatorPayoutReview.PayoutReviewKind, null, 0, null,
                $"Creator payout approved, document {payout.InvoiceNumber}",
                Details(input, reviewerId),
                payout.Request.Id));
            return CreatorPayoutMessages.Approved(payout.InvoiceNumber, cents, result);
        }
        catch (HttpRequestException e) when (CreatorPayoutReview.IsRefusal(e))
        {
            return CreatorPayoutMessages.CheckRefusedByLedger(e);
        }
    }

    private static async Task<string> Reject(
        RewardLedgerClient rewards,
        OpenPayout payout,
        PayoutCheckInput input,
        ulong reviewerId)
    {
        try
        {
            var result = await rewards.Record(new RewardGrantRequest(
                CreatorPayoutReview.RejectionReference(payout.InvoiceNumber),
                payout.AccountId, CreatorPayoutReview.CancellationKind, null, 0, null,
                input.Note,
                Details(input, reviewerId),
                payout.Request.Id));
            return CreatorPayoutMessages.Rejected(
                payout.InvoiceNumber, payout.Request.RemunerationEurCents, result);
        }
        catch (HttpRequestException e) when (CreatorPayoutReview.IsRefusal(e))
        {
            return $"The ledger rejected the rejection, nothing was recorded: {e.Message}";
        }
    }

    private static string Details(PayoutCheckInput input, ulong reviewerId) => CreatorPayoutReview.DetailsJson(
        input.Decision, reviewerId, input.Checks.Codes(), input.TaxStatement, input.Note);
}
