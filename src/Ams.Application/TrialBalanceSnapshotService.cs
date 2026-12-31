using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Finance;

namespace Ams.Application;

public sealed class TrialBalanceSnapshotService : ITrialBalanceSnapshotService
{
    private readonly ITrialBalanceSnapshotRepository _repository;
    public TrialBalanceSnapshotService(ITrialBalanceSnapshotRepository repository) => _repository = repository;
    public Task<int> CaptureAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) => _repository.CaptureAsync(tenantId, userId, cancellationToken);
    public Task<IReadOnlyList<FinancialSourceDto>> SourcesAsync(Guid tenantId, bool includeCommissions, CancellationToken cancellationToken) => _repository.SourcesAsync(tenantId, includeCommissions, cancellationToken);
    public Task<TrialBalanceSnapshotDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => _repository.GetByIdAsync(id, cancellationToken);
    public Task<PagedResult<TrialBalanceSnapshotDto>> SearchAsync(Guid tenantId, string? searchTerm, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default) => _repository.SearchAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken);
    public Task<Guid> CreateAsync(CreateTrialBalanceSnapshotRequest request, CancellationToken cancellationToken = default) => _repository.CreateAsync(request, cancellationToken);
    public Task UpdateAsync(Guid id, UpdateTrialBalanceSnapshotRequest request, CancellationToken cancellationToken = default) => _repository.UpdateAsync(id, request, cancellationToken);
}
