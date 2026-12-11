using System.Net.Http.Json;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.SubscriptionConfig;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    private static string SubscriptionConfigPath(Guid? platformTenantId) => platformTenantId.HasValue
        ? $"api/platform/tenants/{platformTenantId}/subscription-settings/config" : "api/subscription-config";

    public Task<PagedResult<SubscriptionConfigItemDto>?> SearchSubscriptionConfigItemsAsync(Guid tenantId, string kind, string? searchTerm = null, int pageNumber = 1, int pageSize = 50, CancellationToken ct = default, Guid? platformTenantId = null)
        => _httpClient.GetFromJsonAsync<PagedResult<SubscriptionConfigItemDto>>($"{SubscriptionConfigPath(platformTenantId)}?tenantId={tenantId}&kind={Uri.EscapeDataString(kind)}&searchTerm={Uri.EscapeDataString(searchTerm ?? string.Empty)}&pageNumber={pageNumber}&pageSize={pageSize}", ct);

    public async Task<Guid> CreateSubscriptionConfigItemAsync(CreateSubscriptionConfigItemRequest request, CancellationToken ct = default, Guid? platformTenantId = null)
    {
        using var r = await _httpClient.PostAsJsonAsync(SubscriptionConfigPath(platformTenantId), request, ct);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<IdResult>(cancellationToken: ct))!.Id;
    }

    public async Task UpdateSubscriptionConfigItemAsync(Guid id, UpdateSubscriptionConfigItemRequest request, CancellationToken ct = default, Guid? platformTenantId = null)
        => (await _httpClient.PutAsJsonAsync($"{SubscriptionConfigPath(platformTenantId)}/{id}", request, ct)).EnsureSuccessStatusCode();

    public async Task DeleteSubscriptionConfigItemAsync(Guid id, CancellationToken ct = default, Guid? platformTenantId = null)
        => (await _httpClient.DeleteAsync($"{SubscriptionConfigPath(platformTenantId)}/{id}", ct)).EnsureSuccessStatusCode();
}
