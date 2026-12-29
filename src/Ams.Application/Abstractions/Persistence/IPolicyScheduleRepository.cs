using Ams.Application.Features.PolicyLifecycle;

namespace Ams.Application.Abstractions.Persistence;

public interface IPolicyScheduleRepository
{
    Task<int> ImportAsync(PolicyScheduleImportRequest request, Guid? actor, CancellationToken cancellationToken = default);
    Task<PolicySchedulesDto?> GetAsync(Guid tenantId, Guid policyId, CancellationToken cancellationToken = default);
    Task<Guid> SaveLocationAsync(PolicyLocationRecord request, Guid? actor, CancellationToken cancellationToken = default);
    Task<Guid> SaveReinsuranceAsync(PolicyReinsuranceRecord request, Guid? actor, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid id, bool reinsurance, DeletePolicyScheduleRequest request, Guid? actor, CancellationToken cancellationToken = default);
}
