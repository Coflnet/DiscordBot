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
        [MaxLength(CreatorPayoutReview.MaxNoteLength)] string note = "",
        [Summary("invoice_number", "Needed only if several are open")] string invoiceNumber = "")
    {
        if (!await RequireReviewer())
            return;
        await DeferAsync(ephemeral: true);
        try
        {
            var input = new PayoutCheckInput(decision,
                new(identity, sales, amount, payeeAccount, sanctions, tax, rights),
                taxStatement.Trim(), note.Trim(), invoiceNumber.Trim());
            await FollowupAsync(await CheckPayout(user.Id, input),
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
    private async Task<string> CheckPayout(ulong userId, PayoutCheckInput input)
    {
        var error = (input.InvoiceNumber.Length == 0
                ? null
                : CreatorPayoutDocumentService.ValidateInvoiceNumber(input.InvoiceNumber))
            ?? CreatorPayoutReview.ValidateInput(input.Decision, input.Note, input.TaxStatement);
        if (error != null)
            return error;
        var account = await persistence.GetDiscordAccountInfo(userId);
        if (string.IsNullOrWhiteSpace(account?.UserId))
            return "That user has not linked an account (`/update-mc-user`).";
        var ledger = await rewards.GetLedger(account.UserId);
        var (request, selected, notFound) = CreatorPayoutDocumentService.SelectOpenRequest(ledger, input.InvoiceNumber);
        if (request == null)
            return notFound!;
        var payout = new OpenPayout(account.UserId, request, selected!);
        return await CreatorPayoutCheckFlow.Decide(rewards, payout, input, Context.User.Id, ledger,
            () => onboarding.GetLatest(account.UserId));
    }
}
