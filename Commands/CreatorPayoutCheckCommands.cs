using Discord;
using Discord.Interactions;

namespace Coflnet.Discord;

public sealed partial class CreatorReviewCommands
{
    [SlashCommand("payout-check", "Reviewer, step 2: record your check before paying. Guide: /creator payout-help")]
    public async Task PayoutCheck(
        [Summary("user", "The creator's Discord user")] IUser user,
        [Summary("decision", "approve needs all seven checks, reject needs a note")]
        [Choice("approve", CreatorPayoutReview.Approve), Choice("reject", CreatorPayoutReview.Reject)] string decision,
        [Summary("invoice_number", "Invoice number from the request")] string invoiceNumber,
        [Summary("identity", CreatorPayoutReview.TrueIf + CreatorPayoutReview.IdentityCheck)] bool identity = false,
        [Summary("sales", CreatorPayoutReview.TrueIf + CreatorPayoutReview.SalesCheck)] bool sales = false,
        [Summary("amount", CreatorPayoutReview.TrueIf + CreatorPayoutReview.AmountCheck)] bool amount = false,
        [Summary("payee_account", CreatorPayoutReview.TrueIf + CreatorPayoutReview.PayeeAccountCheck)] bool payeeAccount = false,
        [Summary("sanctions", CreatorPayoutReview.TrueIf + CreatorPayoutReview.SanctionsCheck)] bool sanctions = false,
        [Summary("tax", CreatorPayoutReview.TrueIf + CreatorPayoutReview.TaxCheck)] bool tax = false,
        [Summary("rights", CreatorPayoutReview.TrueIf + CreatorPayoutReview.RightsCheck)] bool rights = false,
        [Summary("tax_statement", "Outside DE: where the written tax statement is filed")]
        [MaxLength(CreatorPayoutReview.MaxTaxStatementLength)] string taxStatement = "",
        [Summary("note", "Required to reject. No personal data")]
        [MaxLength(CreatorPayoutReview.MaxNoteLength)] string note = "")
    {
        if (!await RequireReviewer())
            return;
        await DeferAsync(ephemeral: true);
        try
        {
            var input = new PayoutCheckInput(decision,
                new(identity, sales, amount, payeeAccount, sanctions, tax, rights),
                taxStatement.Trim(), note.Trim());
            await FollowupAsync(await CheckPayout(user.Id, invoiceNumber.Trim(), input),
                ephemeral: true, allowedMentions: AllowedMentions.None);
        }
        catch (Exception e)
        {
            // Only the type: a message could echo the note.
            logger.LogError("Creator payout check failed for Discord user {userId}: {type}", user.Id, e.GetType().Name);
            await FollowupAsync(CreatorPayoutMessages.CheckOutcomeUnknown, ephemeral: true);
        }
    }

    /// <summary>Returns the reply for the reviewer.</summary>
    private async Task<string> CheckPayout(ulong userId, string invoiceNumber, PayoutCheckInput input)
    {
        var error = CreatorPayoutDocumentService.ValidateInvoiceNumber(invoiceNumber)
            ?? CreatorPayoutReview.ValidateInput(input.Decision, input.Note, input.TaxStatement);
        if (error != null)
            return error;
        var account = await persistence.GetDiscordAccountInfo(userId);
        if (string.IsNullOrWhiteSpace(account?.UserId))
            return "That user has not linked an account (`/update-mc-user`).";
        var ledger = await rewards.GetLedger(account.UserId);
        var (request, notFound) = CreatorPayoutDocumentService.FindOpenRequest(ledger, invoiceNumber);
        if (request == null)
            return notFound!;
        var payout = new OpenPayout(account.UserId, request, invoiceNumber);
        return await CreatorPayoutCheckFlow.Decide(rewards, payout, input, Context.User.Id, ledger,
            () => onboarding.GetLatest(account.UserId));
    }
}
