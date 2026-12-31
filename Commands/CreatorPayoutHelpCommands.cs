using Discord.Interactions;

namespace Coflnet.Discord;

public sealed partial class CreatorReviewCommands
{
    [SlashCommand("payout-help", "How creator payouts work, step by step")]
    public Task PayoutHelp() =>
        RespondAsync(IsAuthorizedReviewer(Context.User.Id)
            ? CreatorPayoutHelp.ForReviewer()
            : CreatorPayoutHelp.ForCreator(), ephemeral: true);
}
