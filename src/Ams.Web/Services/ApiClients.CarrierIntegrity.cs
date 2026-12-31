using System.Net;
using System.Net.Http.Json;
using Ams.Application.Features.Carriers;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    private const string IntegrityRoute = "api/carriers/integrity";

    public async Task<CarrierIntegrityReport> GetCarrierIntegrityAsync(CancellationToken ct = default)
    {
        using var response = await _httpClient.GetAsync(IntegrityRoute, ct);
        await CheckIntegrityResponse(response, ct);
        return await response.Content.ReadFromJsonAsync<CarrierIntegrityReport>(ct) ?? throw new InvalidOperationException("No integrity report returned.");
    }

    public async Task SubmitCarrierReviewAsync(CarrierReviewRequest request, CancellationToken ct = default)
    {
        using var response = await _httpClient.PostAsJsonAsync($"{IntegrityRoute}/requests", request, ct);
        await CheckIntegrityResponse(response, ct);
    }

    public async Task DecideCarrierReviewAsync(Guid id, CarrierReviewDecision decision, CancellationToken ct = default)
    {
        using var response = await _httpClient.PostAsJsonAsync($"{IntegrityRoute}/requests/{id}/decision", decision, ct);
        await CheckIntegrityResponse(response, ct);
    }

    private static async Task CheckIntegrityResponse(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.Forbidden) throw new InvalidOperationException("A different authorized reviewer is required for decisions. Carrier management or tenant administrator access is required.");
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            var error = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(ct);
            throw new InvalidOperationException(error?.GetValueOrDefault("message") ?? "Refresh and review the current evidence.");
        }
        response.EnsureSuccessStatusCode();
    }
}
