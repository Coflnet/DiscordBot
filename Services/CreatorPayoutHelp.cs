namespace Coflnet.Discord;

/// <summary>The guide shown by `/creator payout-help`.</summary>
public static class CreatorPayoutHelp
{
    /// <summary>Discord refuses longer messages.</summary>
    public const int MaxMessageLength = 2000;

    public static string ForCreator() =>
        """
        **How payouts work**
        1. `/creator balance` shows your available earnings and the payout threshold.
        2. `/creator payout-request` files the request. The payout document is generated for you.
        3. We check every request by hand and then pay to the details you entered.
        Questions, or something entered wrong? Please contact support and quote the invoice number.
        """;

    public static string ForReviewer() =>
        $"""
        **Creator payouts, in this order**
        1. The creator runs `/creator payout-request`; you get the document by DM. **Do not pay yet.**
        2. Check it by hand. Run `/creator payout-check` with the request's `invoice_number` to approve or reject it.
        3. Only after the bot replied **Approved**: send the money.
        4. `/creator payout-complete` with the payment reference, and `paid_on` if you did not pay today.
        `/creator payout-status` shows where each open request stands.

        **The seven checks** (set one to `True` only if you really did it)
        {string.Join("\n", new PayoutChecks().Missing().Select(check => $"- {check}"))}

        **approve** needs all seven. For a creator outside DE, `tax_statement` is needed too: where their written statement is filed (tax residence, entitled to the fees, no German business establishment, business or not).
        **reject** needs a `note` and frees the reserved amount. Use it only if no money was sent yet. The creator is not messaged.

        **Good to know**
        - The record is permanent. No personal data in `note` or `tax_statement`.
        - Avoid paying in the last ten days of a quarter: the day the money arrives decides the tax quarter.
        """;
}
