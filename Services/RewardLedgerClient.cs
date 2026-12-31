using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Coflnet.Discord;

public enum RewardGrantSource
{
    Report = 1,
    Referral = 2
}

public sealed class RewardLedgerClient(
    HttpClient http,
    IConfiguration configuration)
{
    public Task<RewardGrantResult> Record(
        RewardGrantRequest reward,
        CancellationToken cancellationToken = default) =>
        Post(reward, "WRITE_TOKEN", cancellationToken);

    /// <summary>
    /// Appends a PayoutRequest, Payout or PayoutReview entry, which the ledger
    /// authorises with its separate payout token instead of the write token.
    /// </summary>
    public Task<RewardGrantResult> RecordPayout(
        RewardGrantRequest reward,
        CancellationToken cancellationToken = default)
    {
        if (reward.Kind is not (4 or 5 or 7))
            throw new ArgumentException(
                "Only payout requests, payouts and payout reviews use the payout token.", nameof(reward));
        return Post(reward, "PAYOUT_TOKEN", cancellationToken);
    }

    private async Task<RewardGrantResult> Post(
        RewardGrantRequest reward,
        string tokenKey,
        CancellationToken cancellationToken)
    {
        var (baseUri, token) = Credentials(tokenKey);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri(baseUri, "/api/rewards/entries"));
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer", token);
        request.Content = JsonContent.Create(reward);
        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw await Rejection(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<RewardGrantResult>(
            cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException(
                "Reward ledger returned an empty response.");
    }

    private static async Task<HttpRequestException> Rejection(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (body.Length > 300)
            body = body[..300];
        return new HttpRequestException(
            $"Reward ledger rejected the entry ({(int)response.StatusCode}): {body}",
            null, response.StatusCode);
    }

    /// <summary>Our company details for self-billing invoices; null unless all are configured.</summary>
    public PayoutIssuer? GetIssuer()
    {
        var name = configuration["CREATOR_PAYOUT:ISSUER_NAME"];
        var address = configuration["CREATOR_PAYOUT:ISSUER_ADDRESS"];
        var vatId = configuration["CREATOR_PAYOUT:ISSUER_VAT_ID"];
        return string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(address)
            || string.IsNullOrWhiteSpace(vatId)
                ? null
                : new(name.Trim(), address.Trim(), vatId.Trim());
    }

    public async Task<RewardBalanceInfo> GetBalance(
        string rewardAccountId,
        CancellationToken cancellationToken = default)
    {
        var (baseUri, token) = Credentials("WRITE_TOKEN");
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri(baseUri,
                $"/api/rewards/accounts/{Uri.EscapeDataString(rewardAccountId)}/balance"));
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer", token);
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RewardBalanceInfo>(
            cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException(
                "Reward ledger returned an empty response.");
    }

    public async Task<IReadOnlyList<RewardLedgerEntryInfo>> GetLedger(
        string rewardAccountId,
        CancellationToken cancellationToken = default)
    {
        var (baseUri, token) = Credentials("WRITE_TOKEN");
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri(baseUri,
                $"/api/rewards/accounts/{Uri.EscapeDataString(rewardAccountId)}/ledger"));
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer", token);
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<RewardLedgerEntryInfo>>(
            cancellationToken: cancellationToken)
            ?? [];
    }

    private (Uri BaseUri, string Token) Credentials(string tokenKey)
    {
        var token = configuration[$"REWARDS:{tokenKey}"];
        if (!Uri.TryCreate(configuration["REFERRAL_BASE_URL"], UriKind.Absolute,
                out var baseUri)
            || string.IsNullOrEmpty(token) || token.Length < 32)
            throw new InvalidOperationException(
                "Reward ledger write access is not configured.");
        return (baseUri, token!);
    }
}

public record RewardGrantRequest(
    string Reference,
    string RewardAccountId,
    int Kind,
    RewardGrantSource? Source,
    long RemunerationEurCents,
    string? OfferVersion,
    string Reason,
    string? DetailsJson,
    Guid? RelatedEntryId = null);

public record RewardGrantResult(RewardGrantEntry Entry, bool Created);

public record RewardGrantEntry(Guid Id, DateTime CreatedAt = default);

public record RewardBalanceInfo(
    string RewardAccountId,
    string Currency,
    long PendingEurCents,
    long OutstandingEurCents,
    long ReservedEurCents,
    long AvailableEurCents,
    long PayoutThresholdEurCents);

public record RewardLedgerEntryInfo(
    Guid Id,
    string Reference,
    int Kind,
    long RemunerationEurCents,
    string Reason,
    DateTime CreatedAt,
    Guid? RelatedEntryId = null,
    string? DetailsJson = null);
