Coflnet Discord Bot

In the bot DM, run `/creator apply application:<your application text>`.
The bot shows a private preview with the privacy notice; press **Submit application**
to send it to reviewer `267680402594988033`. No message link is needed.
The reviewer receives the text in their bot DM and confirms the outcome with
`/creator review applicant:<Discord ID> application:<application text> residence:<country> capacity:<status>`.
`/creator request-guardian`, `/creator set-status`, and `/creator show` also work
in bot DMs. Applicants receive review and status outcomes by DM.

`/creator balance` privately shows the caller's linked account balance in EUR:
pending, outstanding, reserved for payout, available, and payout threshold.
Creators can link their account with `/update-mc-user`. The balance includes
report and referral rewards on the same account and uses the existing
`REFERRAL_BASE_URL` and `REWARDS:WRITE_TOKEN` configuration.

The `/creator review`, `/creator request-guardian`, `/creator set-status`, and
`/creator show` commands are restricted at runtime solely to Discord account
`267680402594988033`.
They manage immutable Expert seller reviews through SkyReferral. Applicants
can link their Discord and Minecraft accounts, or the reviewer can supply the
verified `minecraft-uuid`. The review command hashes
the application text and references the review interaction (legacy message links
are also accepted and hash the message and attachment metadata); message
contents and identity documents are not copied into the application database.
This reviewed-seller record is separate from SkyModCommands' legacy publisher
list: the legacy list permits only free Configs, while paid publication requires
an approved review with the supported country, capacity and tax route.
Residence, capacity and the privacy-notice version are enough for free
publication. Paid publication also requires the correct tax residence and
settlement or invoice route. A private verification reference remains optional
until payout. Do not request or post identity documents in an ordinary Discord
channel. If payout needs more verification, put it only in the separately
access-controlled payout system and record its opaque reference. A minor's
separate legal representative receives the exact Creator agreement by DM and
accepts it through the bound button; the representative needs a Discord account,
not a Coflnet seller or fee owner. An approved creator age 16+ may publish paid
Configs after that acceptance where paid sellers are supported; elsewhere the
creator may publish free Configs. Payout remains unavailable until the ordinary
payout requirements are complete.

Payouts. Any creator can run `/creator payout-request` for themselves (guild or
bot DM) with no options, or with an optional `amount`. The bot opens a form for legal
name, postal address, bank details, optional VAT id and service period (or pass `name`,
`address`, `bank_details` [and `vat_id`, `period`] as slash options, `;` separating
lines, to skip the form; all three or none). The checks are: linked account, approved
review on the `UkSelfBilling` route (UK VAT business: self-billing invoice, reverse charge) or the `Statement` route (private individual, seller type Individual: payout statement without VAT; a VAT id is refused), amount between the threshold and the available
balance. The creator gets the self-billing invoice (Gutschrift) or payout statement (Abrechnung) PDF and a confirmation;
the reviewer is DMed the PDF, the accounting `{invoice}.booking.json`, the amount to
transfer, the bank details and the requester. The invoice number is generated
(`SB-yyyyMMdd-XXXXXX`, or `PS-...` for Statement, one per creator per day). The reviewer may also pass `user` and
`invoice_number` to request on a creator's behalf; then both files are returned directly.
Name, address and bank details appear only in the PDF and those messages; they are never
stored, logged or sent to the ledger. Reviewer only: `/creator payout-status user:` shows
a creator's balance, whether the threshold is reached, the amount payable, the reviewed
tax route/country and open payout requests, each as `not checked` or `approved on <date>` with the next step.
`/creator payout-help` explains the steps in Discord: reviewers see the seven checks, creators see how to request a payout.

Payout check (required by German tax rules): the reviewer checks every request by hand and
records the result **before** sending money. Order: check, `/creator payout-check`, pay,
`/creator payout-complete`.
`/creator payout-check user: decision: invoice_number: [identity: sales: amount: payee_account: sanctions: tax: rights:] [tax_statement:] [note:]`
(reviewer only). Both decisions require the invoice number from the request. The seven checks:

1. `identity`: the name matches the verified creator and the approval is still valid.
2. `sales`: the sales are genuine; no self-purchases, linked accounts, open refunds or chargebacks.
3. `amount`: the amount matches the ledger.
4. `payee_account`: the bank/PayPal account belongs to the creator.
5. `sanctions`: the sanctions list was checked, no hit.
6. `tax`: tax residence, document route and yearly total were checked.
7. `rights`: no open rights or rule violation on the sold configs.

`decision: approve` needs all seven set to true and a still valid onboarding review. If the
reviewed residence or tax residence is not `DE`, `tax_statement` is required too: a reference
(never the content) to the creator's written statement on tax residence, entitlement to the fees,
no German business establishment, and whether they act as a business. The approval is stored as
ledger kind 7 (payout token) with the onboarding review ID and can be recorded once per request.
If the review changes, reject the unpaid request and ask for a new one. The bot cannot approve
requests with tax residence `NC` because it records no withholding.
`decision: reject` needs a `note` with the reason and appends a `Cancellation`, which releases
the reserved amount; an approved request can still be rejected before payment. The creator is not
messaged automatically. Do not enter personal data in `note`; it is stored in the ledger.
SkyReferral must support kind 7 before this bot version is used, otherwise approvals are refused
and no payout can be completed.

`/creator payout-complete user: payment_reference: [invoice_number:] [paid_on:]` (the number may be omitted when the creator has exactly one open request; several open requests are listed; payment reference for example
`paypal:TXID`) is refused without a recorded approval. It appends the matching `Payout` and reports
the new balance. `paid_on` (yyyy-MM-dd) is the day the money was sent, default today in
Europe/Berlin; future days and days before the request are refused. A day before the recorded
approval is booked, with a warning that the payment preceded the check.

A rejected creator can file again the same day; the generated number then gets the suffix `-2`, `-3`, ...
Configure `REWARDS:PAYOUT_TOKEN` (min 32 characters, separate from the write
token). The payer is always Coflnet GmbH; `CREATOR_PAYOUT:ISSUER_NAME`,
`ISSUER_ADDRESS` and `ISSUER_VAT_ID` default to its details in `appsettings.json`.
For a business, review the entity and adult signatory authority and select its
EU invoice, England/Wales VAT self-billing, or settlement-statement route before
paid publication; business status is not a minor-capacity workaround.
The Discord application prompt must show the current privacy URL and its version
before the applicant submits data; record that same version in the review. The
version records delivery of the notice, not privacy-policy consent.
Configure `REFERRAL_BASE_URL` and the OpenBao-backed
`CREATOR_ONBOARDING:REVIEW_TOKEN` (at least 32 characters).

The `/reward record` command is restricted by the same runtime check to Discord
account `267680402594988033`. It appends an immediately available EUR award for
either a Coflnet reward account or a reporter email using only the existing
SkyReferral reward ledger. Email awards use a stable normalized-email hash, so
later reports accrue to the same balance without storing the address in the
ledger or requiring an account. Verify control of the email and complete the
ordinary identity, tax and payout checks only when settlement is requested.
Supply a stable source reference: retries with the same reference and
fields return the existing entry, while conflicting reuse fails. Only `Report`
and `Referral` are exposed. Use `Referral` only under a versioned offer that
expressly promises EUR; the current referred-user onboarding grant remains
promotional CoflCoins. Evidence must be a namespaced opaque reference; never put
raw identity data in the command. Configure the OpenBao-backed
`REWARDS:WRITE_TOKEN` (at least 32 characters).

A security report that has no Coflnet account still accrues to the same
stable email-hash account. `/reward pending` records an unreviewed `Report`
award (ledger kind `Pending`) for the reporter's email with its own reference,
amount, offer-version and reason; nothing is available for payout yet. Once a
report is confirmed, approve it with `/reward record` using the *same*
`recipient`, `source`, `amount-cents` and `offer-version` as the pending entry
plus its `pending` entry ID — this appends the related `Award` (kind `Award`)
that inherits the pending entry's payout threshold, and `reference` must be a
*new*, not-yet-used value (the ledger keys entries by reference, so reusing the
pending entry's own reference is rejected). If a report is rejected instead,
`/reward cancel` records a `Cancellation` related to the pending entry with a
reason — no amount is needed, since a cancellation always closes the pending
amount at zero. `/reward query` looks up an email's or account's balance
(pending, outstanding, available, payout threshold) and its most recent ledger
entries via the read-only `WRITE_TOKEN`-gated balance/ledger endpoints; the raw
email is only ever hashed client-side, never sent to or stored by the ledger.

## GitHub tokens for /issue

`/issue` files issues as the person who runs it, with their own GitHub token. Each token is a secret
of its own, added exactly like `GitHubToken` and stored next to it, named `GitHubTokens__<discordId>`
(the loader turns `__` into `:`). Never put tokens in `appsettings*.json`.

- **Add or rotate a person**: set `GitHubTokens__<discordId>` the same way `GitHubToken` is set, then
  restart the bot.
- **Remove a person**: delete their `GitHubTokens__<discordId>` and restart.
- **Token scope**: use a fine-grained token limited to the Coflnet repositories, Issues read/write only,
  with an expiry, so a leaked token can do little.
- `GitHubToken` stays required: the bot assigns, adds to the board and autocompletes with it, and it
  also files issues for the original operator unless they have a personal token.

Only the original Discord operator can automatically assign `ekwav-agent` on SkySniper.
Other reports go to `Ekwav` for triage. A maintainer can assign the agent on GitHub later.
If assignment or board placement fails, use the issue link in the confirmation to finish
that step on GitHub. Running `/issue` again would create a duplicate.

## Discord context of an issue

`/issue` links a report message, and the DevServer agent that works on the issue gets its text and images. For a
report in a normal channel it also gets the 20 messages before the report and every message that these or the report
directly reply to, so an explanation sent separately from the screenshots is included. Messages after the report are
only included if they are in a thread started on it. For a report in a thread the agent gets the thread. At most five
images are sent, those of the report first and then those closest to it.

Everyone's messages in that window are passed on, with author names and mentions replaced by opaque references (names typed in the text
only go through the DevServer's privacy filter). Link another
message or use a thread if the channel was used for something unrelated or private.

## Search item on auctions

Right-click a message with screenshots or an item description and select Apps > `Search item on auctions`.
The bot checks up to ten images in order, including forwarded attachments. It skips unrelated images and labels each
match by image number. The first five matches get detailed private replies and additional matches get search links.
When no image matches, the bot searches the message text for one item and details such as stars, runes, skins and pet items.

The private reply shows the recognized title, upgrades and cheapest matching Buy It Now (BIN) listings.
Reveal the spoiler to review additional filters. Use the report link for mistakes and leave out private chat.
Armor colors appear first and remain in the search even when other filters are relaxed. If a color is indicated
but unreadable, the bot withholds price comparisons. It skips lowball estimates for text searches and for colors
without a verified matching price.

If Premium isn’t active, the bot checks again once a minute for ten minutes. When the purchase goes through,
the search runs automatically and replaces the prompt in the same private reply.

The bot processes one screenshot at a time. It matches item names and skins locally against SkyApi's cached `/api/items`
catalogue, trying exact names before Levenshtein matching. If a refresh fails it keeps the last good catalogue.
Only item tags and recognized modifiers go to the auction and pricing APIs. If a preview is unavailable the search
link still works. Counters (kills, price paid, logs cut, ...) are searched with a range of 10%.
Not on the tooltip and therefore never used: base stat boost, item and boss tier, wood singularity, raffle year, which
stat was enriched, owners of cakes, creation time and the color of armor without advanced tooltips (F3 + H).
The number of master stars can only be read with a GUI scale of 2 or higher.
It needs premium or higher and works with the normal tooltip, the Iconographic mod and items on SkyCrypt (default theme).
SkyCrypt uses the font Montserrat (SIL Open Font License 1.1, https://github.com/JulietaUla/Montserrat), the bot has an image
of its letters.

`/screenshot-search-settings` changes what counts as valuable: `min-craft-cost` (default 0) ignores everything that adds
that many coins or less, reforges and enchantments without a market price like those from the enchanting table count as 0.
`max-filters` (default 12) limits how many are used.

The reply omits lowball recommendations for unresolved skins, count-only gems and unreadable master star numbers. It uses the undercut settings of the user (`/cofl set medUndercut`,
`/cofl set lbinUndercut`, ...) from the settings service at `SETTINGS_BASE_URL` and the same calculation as the trade menu
of the mod (`TradeInfoDisplay` in SkyApi), so changes there have to be copied to `Lowball.cs`.

Users can only add the command to their account, and use it in other servers and direct messages, if
**User Install** is enabled for the application in the Discord developer portal (Installation).

## Moderation message retention

Messages of channels that @everyone can see (for voice and stage chat: view and connect) in the
Coflnet server are kept for 48 hours so moderators can see who wrote messages that scammers deleted,
using `/message-history` (Manage Messages in the channel). Private channels, private threads, DMs,
other guilds, ephemeral messages and the bot's own messages are never stored. Messages sent while the
bot is offline are missed.

- **What**: author id and username, invoking user of app messages, content (complete and unmodified),
  embeds (including image, thumbnail and author urls), forwarded messages (text, embeds, attachments),
  components, polls, sticker names, attachment names and URLs, creation time. Attachment files are
  never downloaded or stored, only the file name and URL text.
- **Edits**: the original is never overwritten. Every accepted update (an edit with an edit timestamp,
  or the completed response of a deferred app command) is stored as its own version, keyed by the
  receive time in unix ms (strictly increasing within the process, 0 is the message as delivered), so a
  later update such as embed suppression can never replace a fuller version. Duplicate deliveries may
  add rows. Link previews, pins, loading placeholders and partial updates without content or
  timestamp are ignored. A loading placeholder that was posted is labelled as such.
- **Reading**: `/message-history` pages by message, so one message with hundreds of edits cannot hide
  other messages.
  - With several messages (`count` 2 to 10, or omitted) each message shows its first and last versions,
    read within a byte budget of about 600 KiB per message (first and last always, middle versions are
    dropped first). When versions in between were not read, the note for that message gives the options
    for the detail mode.
  - With `count` 1 the command pages through the versions of one message: one contiguous run of at most
    200 versions or 2 MiB of stored data, starting at the first version. The reply names the options for
    the next page: `before` (that message id + 1, so the same message is read again), `count` 1 and
    `after-version`, the version of the last row in the page (unreadable rows included, so the cursor
    always advances). `after-version` is only valid with `before` and `count` 1. "No further versions
    follow" is only said when a look-ahead row found nothing. If the message expired between two pages
    the command says so instead of showing another message. Following the cursor reaches every stored
    version, one page per command run.
  - The reply shows at most three versions per message in the body. The complete result of what was
    read is attached as `message-history.json`; versions are never dropped from it (pages are shortened
    from their end instead, and the cursor moves back with them).
- **Where**: Scylla table `retained_messages`. Only channel id, UTC day, message id and version are in
  clear, everything else is one `payload` blob encrypted with AES-256-GCM (random nonce per message,
  format version, channel id, message id and version authenticated). Rows expire after 48 hours
  (table TTL and a TTL on every insert) and leave the disk later when compaction drops the expired
  sstables. Nothing is exposed over HTTP and message text is never logged.
- **Key**: `MESSAGE_RETENTION:ENCRYPTION_KEY`, base64 of exactly 32 random bytes, dedicated to this
  feature. In OpenBao KV the field is named `MESSAGE_RETENTION__ENCRYPTION_KEY` (the loader turns `__`
  into `:`). `scripts/set-retention-key.sh --execute` creates it there (without `--execute` it only
  prints the plan), restart the bot afterwards. Without a valid key nothing is stored and the
  command says retention is not configured; the bot works as before. Losing or rotating the key makes
  the stored (up to 48 hours of) messages unreadable, they are skipped and counted in the reply.
  Creating the table is retried in the background with backoff, nothing is stored until it exists.
- **Who can read it**: moderators with Manage Messages in the channel via the ephemeral command, and
  anyone holding both the key and Scylla access. When the reply shortens something, hides versions or
  attachment URLs are not shown, the complete result is attached as `message-history.json`.
