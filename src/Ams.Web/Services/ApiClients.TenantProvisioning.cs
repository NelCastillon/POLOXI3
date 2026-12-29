using System.Net.Http.Json;
using Ams.Application.Features.Tenants;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    public async Task<IReadOnlyList<TenantAdministratorInvitationDto>> GetTenantAdministratorInvitationsAsync(Guid tenantId)
        => await _httpClient.GetFromJsonAsync<List<TenantAdministratorInvitationDto>>($"api/platform/tenants/{tenantId}/provisioning/invitations") ?? [];
    public async Task IssueTenantAdministratorInvitationAsync(Guid tenantId)
    {
        using var response = await _httpClient.PostAsync($"api/platform/tenants/{tenantId}/provisioning/invitations", null);
        await EnsureOnboardingSuccessAsync(response);
    }
    public async Task RevokeTenantAdministratorInvitationAsync(Guid tenantId, Guid invitationId)
    {
        using var response = await _httpClient.PostAsync($"api/platform/tenants/{tenantId}/provisioning/invitations/{invitationId}/revoke", null);
        await EnsureOnboardingSuccessAsync(response);
    }
    public async Task SetupTenantProvisioningAsync(Guid tenantId, TenantProvisioningSetupRequest request)
    {
        using var response = await _httpClient.PostAsJsonAsync($"api/platform/tenants/{tenantId}/provisioning/setup", request);
        await EnsureOnboardingSuccessAsync(response);
    }
    public async Task AcceptTenantAdministratorInvitationAsync(AcceptTenantAdministratorInvitationRequest request)
    {
        using var response = await _httpClient.PostAsJsonAsync("api/tenant-onboarding/invitations/accept", request);
        await EnsureOnboardingSuccessAsync(response);
    }
}
