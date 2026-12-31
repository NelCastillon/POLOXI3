using System.Net;
using System.Net.Http.Json;
using Ams.Application.Features.Finance;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    private const string FinancialRoute = "api/finance/integrity";

    public async Task<FinancialReport> GetFinancialIntegrityAsync(CancellationToken ct = default)
    {
        using var response = await _httpClient.GetAsync(FinancialRoute, ct);
        await CheckFinancialAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<FinancialReport>(ct) ?? throw new InvalidOperationException("Missing financial report.");
    }

    public async Task SubmitFinancialReviewAsync(FinancialReviewRequest request, CancellationToken ct = default)
    {
        using var response = await _httpClient.PostAsJsonAsync($"{FinancialRoute}/requests", request, ct);
        await CheckFinancialAsync(response, ct);
    }

    public async Task DecideFinancialReviewAsync(Guid id, FinancialDecision decision, CancellationToken ct = default)
    {
        using var response = await _httpClient.PostAsJsonAsync($"{FinancialRoute}/requests/{id}/decision", decision, ct);
        await CheckFinancialAsync(response, ct);
    }

    private static async Task CheckFinancialAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.Forbidden) throw new InvalidOperationException("Financial access denied. Decisions require a different authorized manager or tenant administrator.");
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            var error = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(ct);
            throw new InvalidOperationException(error?.GetValueOrDefault("message") ?? "Refresh the queue.");
        }
        response.EnsureSuccessStatusCode();
    }
}
