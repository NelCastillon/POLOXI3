using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Operations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/ops/tasks")]
public sealed class TaskItemsController : ControllerBase
{
    private readonly ITaskItemService _service;
    public TaskItemsController(ITaskItemService service) => _service = service;

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out _)) return Forbid();
        var item = await _service.GetByIdAsync(tenantId, id, cancellationToken);
        return item is null ? NotFound() : Ok(item);
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] string? stageCode, [FromQuery] string? statusCode, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 50, [FromQuery] bool mine = false, CancellationToken cancellationToken = default)
    {
        if (!TryGetScope(out var scope, out var actor) || scope != tenantId) return Forbid();
        if (pageNumber < 1 || pageSize is < 1 or > 250) return BadRequest("Invalid task page or page size.");
        return Ok(await _service.SearchAsync(scope, searchTerm, stageCode, statusCode, pageNumber, pageSize, mine ? actor : null, cancellationToken));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateTaskItemRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var actor, write: true) || tenantId != request.TenantId) return Forbid();
        request.CreatedByUserId = actor;
        return Ok(await _service.CreateAsync(request, cancellationToken));
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateTaskItemRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var actor, write: true)) return Forbid();
        request.ModifiedByUserId = actor;
        return await _service.UpdateAsync(tenantId, id, request, cancellationToken) ? NoContent() : NotFound();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var actor, write: true)) return Forbid();
        return await _service.DeleteAsync(tenantId, id, actor, cancellationToken) ? NoContent() : NotFound();
    }

    private bool TryGetScope(out Guid tenantId, out Guid actor, bool write = false)
    {
        tenantId = AuthenticatedRequestContext.GetTenantId(User).GetValueOrDefault();
        actor = AuthenticatedRequestContext.GetUserId(User).GetValueOrDefault();
        return User.Identity?.IsAuthenticated == true && tenantId != Guid.Empty && actor != Guid.Empty
            && (AuthenticatedRequestContext.CanManageTasks(User, tenantId)
                || (!write && (User.HasClaim("permission", "TASK_VIEW") || User.HasClaim("permission", "WORKFLOW_VIEW"))));
    }
}
