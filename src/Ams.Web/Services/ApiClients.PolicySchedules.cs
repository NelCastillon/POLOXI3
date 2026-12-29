using System.Net.Http.Json;
using Ams.Application.Features.PolicyLifecycle;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    public async Task ImportPolicySchedulesAsync(PolicyScheduleImportRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.PostAsJsonAsync($"api/policies/{request.PolicyId}/schedules/import", request, cancellationToken);
        await EnsureSuccessWithDetailsAsync(response, cancellationToken);
    }
    public Task<PolicySchedulesDto?> GetPolicySchedulesAsync(Guid tenantId, Guid policyId, CancellationToken cancellationToken = default)
        => _httpClient.GetFromJsonAsync<PolicySchedulesDto>($"api/policies/{policyId}/schedules?tenantId={tenantId}", cancellationToken);

    public async Task SavePolicyScheduleAsync(PolicyScheduleRecord request, CancellationToken cancellationToken = default)
    {
        var path = request is PolicyReinsuranceRecord ? "reinsurance" : "locations";
        using var response = request is PolicyReinsuranceRecord reinsurance
            ? await _httpClient.PostAsJsonAsync($"api/policies/{request.PolicyId}/schedules/{path}", reinsurance, cancellationToken)
            : await _httpClient.PostAsJsonAsync($"api/policies/{request.PolicyId}/schedules/{path}", (PolicyLocationRecord)request, cancellationToken);
        await EnsureSuccessWithDetailsAsync(response, cancellationToken);
    }

    public async Task RemovePolicyScheduleAsync(Guid id, bool reinsurance, DeletePolicyScheduleRequest request, CancellationToken cancellationToken = default)
    {
        var path = reinsurance ? "reinsurance" : "locations";
        using var response = await _httpClient.PostAsJsonAsync($"api/policies/{request.PolicyId}/schedules/{path}/{id}/remove", request, cancellationToken);
        await EnsureSuccessWithDetailsAsync(response, cancellationToken);
    }
}
