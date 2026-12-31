using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Operations;

namespace Ams.Application.Abstractions.Persistence;

public interface ITaskItemRepository
{
    Task<TaskItemDto?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default);
    Task<PagedResult<TaskItemDto>> SearchAsync(Guid tenantId, string? searchTerm, string? stageCode, string? statusCode, int pageNumber, int pageSize, Guid? assignedToUserId, CancellationToken cancellationToken);
    Task<Guid> CreateAsync(CreateTaskItemRequest request, CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(Guid tenantId, Guid id, UpdateTaskItemRequest request, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(Guid tenantId, Guid id, Guid modifiedByUserId, CancellationToken cancellationToken = default);
}
