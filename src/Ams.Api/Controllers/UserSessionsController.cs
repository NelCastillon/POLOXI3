using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize(Roles = "SYSTEM_ADMIN,TENANT_ADMIN")]
[Route("api/platform/sessions")]
public sealed class UserSessionsController : ControllerBase
{
    private readonly IUserSessionService _service;
    public UserSessionsController(IUserSessionService service) => _service = service;

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || tenantId == Guid.Empty) return Forbid();
        var item = await _service.GetByIdAsync(id, cancellationToken);
        return item?.TenantId == tenantId ? Ok(item) : NotFound();
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] Guid? userId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
            ? Ok(await _service.SearchAsync(tenantId, userId, searchTerm, pageNumber, pageSize, cancellationToken)) : Forbid();

    [HttpPost("{id:guid}/revoke")]
    public async Task<IActionResult> Revoke(Guid id, [FromQuery] string? reason, CancellationToken cancellationToken = default)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || tenantId == Guid.Empty) return Forbid();
        return await _service.RevokeAsync(tenantId, id, reason, cancellationToken) ? NoContent() : NotFound();
    }

    [HttpPost("revoke-all")]
    public async Task<IActionResult> RevokeAll([FromQuery] Guid tenantId, [FromQuery] Guid? userId, [FromQuery] string? reason, CancellationToken cancellationToken = default)
    {
        if (!AuthenticatedRequestContext.HasTenantAccess(User, tenantId)) return Forbid();
        await _service.RevokeAllAsync(tenantId, userId, reason, cancellationToken);
        return NoContent();
    }
}
