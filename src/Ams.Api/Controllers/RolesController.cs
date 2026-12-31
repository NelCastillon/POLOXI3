using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Iam;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController, Authorize]
[Route("api/[controller]")]
public sealed class RolesController : ControllerBase
{
    private readonly IRoleService _service;
    public RolesController(IRoleService service) => _service = service;

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        return item is null ? NotFound() : item.TenantId == Guid.Empty || AuthenticatedRequestContext.HasTenantAccess(User, item.TenantId) ? Ok(item) : NotFound();
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => AuthenticatedRequestContext.HasTenantAccess(User, tenantId) ? Ok(await _service.SearchAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken)) : Forbid();

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateRoleRequest request, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.CanManageRoles(User, request.TenantId)) return Forbid();
        if (request.IsSystemRole || IsReserved(request.RoleCode)) return BadRequest("Reserved roles are managed through platform provisioning.");
        if (string.IsNullOrWhiteSpace(request.RoleCode) || request.RoleCode.Contains(',')) return BadRequest("Enter a single role code without commas.");
        request.CreatedByUserId = AuthenticatedRequestContext.GetUserId(User);
        var id = await _service.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id }, new { id });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateRoleRequest request, CancellationToken cancellationToken)
    {
        if (!await CanEditRoleAsync(id, cancellationToken)) return Forbid();
        request.RoleId = id;
        request.ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _service.UpdateAsync(request, cancellationToken);
        return NoContent();
    }

    [HttpPatch("{id:guid}/activate")]
    public async Task<IActionResult> Activate(Guid id, [FromQuery] Guid? modifiedByUserId, CancellationToken cancellationToken)
    {
        if (!await CanEditRoleAsync(id, cancellationToken)) return Forbid();
        await _service.SetActiveAsync(id, true, AuthenticatedRequestContext.GetUserId(User), cancellationToken);
        return NoContent();
    }

    [HttpPatch("{id:guid}/deactivate")]
    public async Task<IActionResult> Deactivate(Guid id, [FromQuery] Guid? modifiedByUserId, CancellationToken cancellationToken)
    {
        if (!await CanEditRoleAsync(id, cancellationToken)) return Forbid();
        await _service.SetActiveAsync(id, false, AuthenticatedRequestContext.GetUserId(User), cancellationToken);
        return NoContent();
    }

    private async Task<bool> CanEditRoleAsync(Guid id, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || !AuthenticatedRequestContext.CanManageRoles(User, tenantId)) return false;
        var role = await _service.GetByIdAsync(id, cancellationToken);
        return role is not null && role.TenantId == tenantId && !role.IsSystemRole && !IsReserved(role.RoleCode);
    }

    internal static bool IsReserved(string roleCode)
        => string.Equals(roleCode?.Trim(), "SYSTEM_ADMIN", StringComparison.OrdinalIgnoreCase)
            || string.Equals(roleCode?.Trim(), "TENANT_ADMIN", StringComparison.OrdinalIgnoreCase);
}
