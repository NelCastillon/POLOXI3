using Ams.Application.Features.SubmissionIntake;

namespace Ams.Application.Abstractions.Persistence;

public interface IIntakeCoverageCatalogRepository
{
    Task<IReadOnlyList<IntakeCoverageDefinition>> GetAsync(Guid tenantId, CancellationToken cancellationToken = default);
}
