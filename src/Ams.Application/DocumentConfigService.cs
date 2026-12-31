using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.DocumentConfig;

namespace Ams.Application;

public sealed class DocumentConfigService : IDocumentConfigService
{
    private readonly IDocumentConfigRepository _repo;
    public DocumentConfigService(IDocumentConfigRepository repo) => _repo = repo;

    public Task<DocumentConfigItemDto?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct = default) => _repo.GetByIdAsync(tenantId, id, ct);
    public Task<PagedResult<DocumentConfigItemDto>> SearchAsync(Guid tenantId, string? kind, string? searchTerm, int pageNumber = 1, int pageSize = 50, CancellationToken ct = default) => _repo.SearchAsync(tenantId, kind, searchTerm, pageNumber, pageSize, ct);
    public Task<PagedResult<DocumentConfigItemDto>> SearchGroupsAsync(Guid tenantId, string? searchTerm, int pageNumber = 1, int pageSize = 50, CancellationToken ct = default) => _repo.SearchGroupsAsync(tenantId, searchTerm, pageNumber, pageSize, ct);
    public Task<Guid> CreateAsync(CreateDocumentConfigItemRequest request, CancellationToken ct = default) => _repo.CreateAsync(request, ct);
    public Task<Guid> CreateGroupAsync(CreateDocumentGroupRequest request, CancellationToken ct = default) => _repo.CreateGroupAsync(request, ct);
    public Task<bool> UpdateAsync(Guid tenantId, Guid id, UpdateDocumentConfigItemRequest request, CancellationToken ct = default) => _repo.UpdateAsync(tenantId, id, request, ct);
    public Task<bool> UpdateGroupAsync(Guid tenantId, Guid id, UpdateDocumentGroupRequest request, CancellationToken ct = default) => _repo.UpdateGroupAsync(tenantId, id, request, ct);
    public Task<bool> DeleteAsync(Guid tenantId, Guid id, CancellationToken ct = default) => _repo.DeleteAsync(tenantId, id, ct);
    public Task<bool> DeleteGroupAsync(Guid tenantId, Guid id, CancellationToken ct = default) => _repo.DeleteGroupAsync(tenantId, id, ct);
}
