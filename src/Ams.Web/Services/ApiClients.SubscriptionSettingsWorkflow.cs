using System.Net.Http.Json;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.TenantSettings;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    private static string SubscriptionWorkflowPath(Guid? platformTenantId, string? pageCode) => platformTenantId.HasValue
        ? $"api/platform/tenants/{platformTenantId}/subscription-settings/workflow/{Uri.EscapeDataString(pageCode ?? throw new ArgumentNullException(nameof(pageCode)))}" : "api/subscription-settings/workflow";

    public Task<IReadOnlyList<SubscriptionSettingsWorkflowItemDto>?> GetSubscriptionSettingsWorkflowAsync(Guid tenantId, string pageCode, CancellationToken cancellationToken = default, Guid? platformTenantId = null)
        => _httpClient.GetFromJsonAsync<IReadOnlyList<SubscriptionSettingsWorkflowItemDto>>($"{SubscriptionWorkflowPath(platformTenantId, pageCode)}?tenantId={tenantId}&pageCode={Uri.EscapeDataString(pageCode)}", cancellationToken);

    public async Task<Guid> CreateSubscriptionSettingsWorkflowAsync(CreateSubscriptionSettingsWorkflowItemRequest request, CancellationToken cancellationToken = default, Guid? platformTenantId = null)
    {
        using var response = await _httpClient.PostAsJsonAsync(SubscriptionWorkflowPath(platformTenantId, request.PageCode), request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<IdResult>(cancellationToken: cancellationToken);
        return result!.Id;
    }

    public async Task UpdateSubscriptionSettingsWorkflowAsync(Guid workflowItemId, UpdateSubscriptionSettingsWorkflowItemRequest request, CancellationToken cancellationToken = default, Guid? platformTenantId = null, string? pageCode = null)
    {
        using var response = await _httpClient.PutAsJsonAsync($"{SubscriptionWorkflowPath(platformTenantId, pageCode)}/{workflowItemId}", request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task AdvanceSubscriptionSettingsWorkflowAsync(Guid workflowItemId, AdvanceSubscriptionSettingsWorkflowRequest request, CancellationToken cancellationToken = default, Guid? platformTenantId = null, string? pageCode = null)
    {
        using var response = await _httpClient.PatchAsJsonAsync($"{SubscriptionWorkflowPath(platformTenantId, pageCode)}/{workflowItemId}/advance", request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task DeleteSubscriptionSettingsWorkflowAsync(Guid workflowItemId, Guid? modifiedByUserId = null, CancellationToken cancellationToken = default, Guid? platformTenantId = null, string? pageCode = null)
    {
        using var response = await _httpClient.DeleteAsync($"{SubscriptionWorkflowPath(platformTenantId, pageCode)}/{workflowItemId}?modifiedByUserId={modifiedByUserId}", cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
