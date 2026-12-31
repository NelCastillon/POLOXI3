using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.PortalConfig;

namespace Ams.Application;

public sealed class PortalConfigService : IPortalConfigService
{
    private readonly IPortalConfigRepository _repo;
    public PortalConfigService(IPortalConfigRepository repo) => _repo = repo;

    public Task<PortalConfigItemDto?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct = default) => _repo.GetByIdAsync(tenantId, id, ct);
    public Task<PagedResult<PortalConfigItemDto>> SearchAsync(Guid tenantId, string kind, string? searchTerm, int pageNumber = 1, int pageSize = 50, CancellationToken ct = default) => _repo.SearchAsync(tenantId, kind, searchTerm, pageNumber, pageSize, ct);
    public Task<Guid> CreateAsync(CreatePortalConfigItemRequest request, CancellationToken ct = default) => _repo.CreateAsync(request, ct);
    public Task<bool> UpdateAsync(Guid tenantId, Guid id, UpdatePortalConfigItemRequest request, CancellationToken ct = default) => _repo.UpdateAsync(tenantId, id, request, ct);
    public Task<bool> DeleteAsync(Guid tenantId, Guid id, CancellationToken ct = default) => _repo.DeleteAsync(tenantId, id, ct);
}
