using System.Net.Http.Json;
using Ams.Application.Features.Tenants;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    public async Task SubmitTenantOnboardingAsync(SubmitTenantOnboardingRequest request)
    {
        using var response = await _httpClient.PostAsJsonAsync("api/tenant-onboarding/requests", request);
        await EnsureOnboardingSuccessAsync(response);
    }

    public async Task VerifyTenantOnboardingAsync(string token)
    {
        using var response = await _httpClient.PostAsJsonAsync("api/tenant-onboarding/verify", new VerifyTenantOnboardingRequest(token));
        await EnsureOnboardingSuccessAsync(response);
    }

    public async Task<IReadOnlyList<TenantOnboardingRequestDto>> GetTenantOnboardingRequestsAsync()
        => await _httpClient.GetFromJsonAsync<List<TenantOnboardingRequestDto>>("api/tenant-onboarding/requests") ?? [];

    public async Task ReviewTenantOnboardingAsync(Guid id, ReviewTenantOnboardingRequest request)
    {
        using var response = await _httpClient.PostAsJsonAsync($"api/tenant-onboarding/requests/{id}/review", request);
        await EnsureOnboardingSuccessAsync(response);
    }

    private static async Task EnsureOnboardingSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync();
        throw new HttpRequestException($"Onboarding request failed ({(int)response.StatusCode}): {body}", null, response.StatusCode);
    }

    public async Task CompleteTenantOnboardingRegistryAsync(Guid id)
    {
        using var response = await _httpClient.PostAsync($"api/tenant-onboarding/requests/{id}/registry", null);
        await EnsureOnboardingSuccessAsync(response);
    }
}
