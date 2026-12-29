using System.Net.Http.Json;
using Ams.Application.Abstractions.Services;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    public Task<TenantDomainHostingState?> GetTenantDomainHostingAsync(Guid id, CancellationToken cancellationToken = default)
        => _httpClient.GetFromJsonAsync<TenantDomainHostingState>($"api/tenant-domains/{id}/hosting", cancellationToken);

    public async Task<TenantDomainHostingState?> BindTenantDomainHostingAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.PostAsync($"api/tenant-domains/{id}/hosting", null, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<TenantDomainHostingState>(cancellationToken: cancellationToken);
    }
}
