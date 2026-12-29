using System.Net.Http.Json;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    public Task<PagedResult<UserDto>?> GetPlatformTenantUsersAsync(Guid tenantId, int pageNumber = 1, int pageSize = 100)
        => _httpClient.GetFromJsonAsync<PagedResult<UserDto>>($"api/platform/tenants/{tenantId}/users?pageNumber={pageNumber}&pageSize={pageSize}");

    public Task<PagedResult<AuditLogDto>?> GetPlatformTenantAuditAsync(Guid tenantId, int pageNumber = 1, int pageSize = 25)
        => _httpClient.GetFromJsonAsync<PagedResult<AuditLogDto>>($"api/platform/tenants/{tenantId}/audit?pageNumber={pageNumber}&pageSize={pageSize}");

    public Task<TenantBrandingDto?> GetPlatformTenantBrandingAsync(Guid tenantId)
        => _httpClient.GetFromJsonAsync<TenantBrandingDto>($"api/platform/tenants/{tenantId}/branding");

    public Task<IEnumerable<ConfigurationSettingDto>?> GetPlatformTenantConfigurationAsync(Guid tenantId)
        => _httpClient.GetFromJsonAsync<IEnumerable<ConfigurationSettingDto>>($"api/platform/tenants/{tenantId}/configuration");

    public async Task SavePlatformTenantConfigurationAsync(Guid tenantId, IEnumerable<UpsertTenantSettingModel> settings)
    {
        using var response = await _httpClient.PutAsJsonAsync($"api/platform/tenants/{tenantId}/configuration", settings);
        response.EnsureSuccessStatusCode();
    }

    public async Task UpdatePlatformTenantBrandingAsync(Guid tenantId, Ams.Application.Features.Tenants.UpdateTenantBrandingRequest request)
    {
        using var response = await _httpClient.PutAsJsonAsync($"api/platform/tenants/{tenantId}/branding", request);
        response.EnsureSuccessStatusCode();
    }

    public async Task ResetPlatformTenantBrandingAsync(Guid tenantId)
    {
        using var response = await _httpClient.PostAsync($"api/platform/tenants/{tenantId}/branding/reset", null);
        response.EnsureSuccessStatusCode();
    }
}
