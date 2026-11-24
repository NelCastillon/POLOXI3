using Legal.Application.Features.Intelligence.Decision;

namespace Legal.Application.Abstractions.Persistence;

public interface IRealPropertyRepository
{
    Task<RealPropertyConfiguration> GetConfigurationAsync(Guid tenantId, Guid matterId, CancellationToken cancellationToken = default);
    Task<RealPropertyProfileDto?> GetProfileAsync(Guid tenantId, Guid matterId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RealPropertyChangeDto>> GetChangesAsync(Guid tenantId, Guid matterId, CancellationToken cancellationToken = default);
    Task SaveSummaryAsync(Guid tenantId, Guid userId, Guid matterId, SaveRealPropertySummaryRequest request, CancellationToken cancellationToken = default);
    Task<Guid> SaveRecordAsync(Guid tenantId, Guid userId, Guid matterId, SaveRealPropertyRecordRequest request, CancellationToken cancellationToken = default);
    Task DeleteRecordAsync(Guid tenantId, Guid userId, Guid matterId, Guid recordId, CancellationToken cancellationToken = default, byte[]? expectedVersion = null);
}
