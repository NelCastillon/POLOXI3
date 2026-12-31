using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.DocumentConfig;

namespace Ams.Application.Abstractions.Persistence;

public interface IDocumentConfigRepository
{
    Task<DocumentConfigItemDto?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct = default);
    Task<PagedResult<DocumentConfigItemDto>> SearchAsync(Guid tenantId, string? kind, string? searchTerm, int pageNumber = 1, int pageSize = 50, CancellationToken ct = default);
    Task<PagedResult<DocumentConfigItemDto>> SearchGroupsAsync(Guid tenantId, string? searchTerm, int pageNumber = 1, int pageSize = 50, CancellationToken ct = default);
    Task<Guid> CreateAsync(CreateDocumentConfigItemRequest request, CancellationToken ct = default);
    Task<Guid> CreateGroupAsync(CreateDocumentGroupRequest request, CancellationToken ct = default);
    Task<bool> UpdateAsync(Guid tenantId, Guid id, UpdateDocumentConfigItemRequest request, CancellationToken ct = default);
    Task<bool> UpdateGroupAsync(Guid tenantId, Guid id, UpdateDocumentGroupRequest request, CancellationToken ct = default);
    Task<bool> DeleteAsync(Guid tenantId, Guid id, CancellationToken ct = default);
    Task<bool> DeleteGroupAsync(Guid tenantId, Guid id, CancellationToken ct = default);
}
