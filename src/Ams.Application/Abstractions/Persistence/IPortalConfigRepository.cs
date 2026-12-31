using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.PortalConfig;

namespace Ams.Application.Abstractions.Persistence;

public interface IPortalConfigRepository
{
    Task<PortalConfigItemDto?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct = default);
    Task<PagedResult<PortalConfigItemDto>> SearchAsync(Guid tenantId, string kind, string? searchTerm, int pageNumber = 1, int pageSize = 50, CancellationToken ct = default);
    Task<Guid> CreateAsync(CreatePortalConfigItemRequest request, CancellationToken ct = default);
    Task<bool> UpdateAsync(Guid tenantId, Guid id, UpdatePortalConfigItemRequest request, CancellationToken ct = default);
    Task<bool> DeleteAsync(Guid tenantId, Guid id, CancellationToken ct = default);
}
