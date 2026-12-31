using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Operations;

namespace Ams.Application;

public sealed class TaskItemService : ITaskItemService
{
    private readonly ITaskItemRepository _repository;

    public TaskItemService(ITaskItemRepository repository) => _repository = repository;

    public Task<TaskItemDto?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default)
        => _repository.GetByIdAsync(tenantId, id, cancellationToken);

    public Task<PagedResult<TaskItemDto>> SearchAsync(Guid tenantId, string? searchTerm, string? stageCode, string? statusCode, int pageNumber, int pageSize, Guid? assignedToUserId, CancellationToken cancellationToken)
        => _repository.SearchAsync(tenantId, searchTerm, stageCode, statusCode, pageNumber, pageSize, assignedToUserId, cancellationToken);

    public Task<Guid> CreateAsync(CreateTaskItemRequest request, CancellationToken cancellationToken = default)
        => _repository.CreateAsync(request, cancellationToken);

    public Task<bool> UpdateAsync(Guid tenantId, Guid id, UpdateTaskItemRequest request, CancellationToken cancellationToken = default)
        => _repository.UpdateAsync(tenantId, id, request, cancellationToken);

    public Task<bool> DeleteAsync(Guid tenantId, Guid id, Guid modifiedByUserId, CancellationToken cancellationToken = default)
        => _repository.DeleteAsync(tenantId, id, modifiedByUserId, cancellationToken);
}
