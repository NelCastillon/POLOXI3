using System.Net.Http.Json;
using Ams.Application.Features.Billing;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    public async Task<List<EndorsementAccountingOption>> GetEndorsementAccountingOptionsAsync(Guid tenantId)
        => await _httpClient.GetFromJsonAsync<List<EndorsementAccountingOption>>($"api/endorsement-accounting/options?tenantId={tenantId}") ?? [];
    public async Task<List<EndorsementChartAccountDto>> GetEndorsementChartAccountsAsync(Guid tenantId)
        => await _httpClient.GetFromJsonAsync<List<EndorsementChartAccountDto>>($"api/endorsement-accounting/chart-accounts?tenantId={tenantId}") ?? [];
    public async Task<List<EndorsementCreditDto>> GetEndorsementCreditsAsync(Guid tenantId)
        => await _httpClient.GetFromJsonAsync<List<EndorsementCreditDto>>($"api/endorsement-accounting/credits?tenantId={tenantId}") ?? [];
    public async Task<List<EndorsementCreditTargetDto>> GetEndorsementCreditTargetsAsync(Guid tenantId, Guid creditId)
        => await _httpClient.GetFromJsonAsync<List<EndorsementCreditTargetDto>>($"api/endorsement-accounting/credits/{creditId}/targets?tenantId={tenantId}") ?? [];
    public async Task<List<EndorsementCreditAllocationDto>> GetEndorsementCreditAllocationsAsync(Guid tenantId, Guid creditId)
        => await _httpClient.GetFromJsonAsync<List<EndorsementCreditAllocationDto>>($"api/endorsement-accounting/credits/{creditId}/allocations?tenantId={tenantId}") ?? [];
    public async Task UpdateEndorsementAccountingOptionAsync(Guid id, UpdateEndorsementAccountingOptionRequest request)
    {
        using var response = await _httpClient.PutAsJsonAsync($"api/endorsement-accounting/options/{id}", request);
        await EnsureSuccessWithDetailsAsync(response, default);
    }
    public async Task AllocateEndorsementCreditAsync(Guid creditId, AllocateEndorsementCreditRequest request)
    {
        using var response = await _httpClient.PostAsJsonAsync($"api/endorsement-accounting/credits/{creditId}/allocations", request);
        await EnsureSuccessWithDetailsAsync(response, default);
    }
    public async Task ReverseEndorsementCreditAsync(Guid tenantId, Guid creditId, Guid allocationId)
    {
        using var response = await _httpClient.PostAsync($"api/endorsement-accounting/credits/{creditId}/allocations/{allocationId}/reverse?tenantId={tenantId}", null);
        await EnsureSuccessWithDetailsAsync(response, default);
    }
}
