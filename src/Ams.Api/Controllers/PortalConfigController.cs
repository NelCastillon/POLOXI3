using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.PortalConfig;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize(Policy = "PortalAdministration")]
[Route("api/portal-config")]
public sealed class PortalConfigController : ControllerBase
{
    private readonly IPortalConfigService _service;
    public PortalConfigController(IPortalConfigService service) => _service = service;

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
        => AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || tenantId == Guid.Empty
            ? Forbid() : await _service.GetByIdAsync(tenantId, id, ct) is { } item ? Ok(item) : NotFound();

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] string kind, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
        => AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
            ? Ok(await _service.SearchAsync(tenantId, kind, searchTerm, pageNumber, pageSize, ct)) : Forbid();

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreatePortalConfigItemRequest request, CancellationToken ct)
    {
        if (!AuthenticatedRequestContext.HasTenantAccess(User, request.TenantId)) return Forbid();
        var id = await _service.CreateAsync(request, ct);
        return CreatedAtAction(nameof(GetById), new { id }, new { id });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdatePortalConfigItemRequest request, CancellationToken ct)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || tenantId == Guid.Empty) return Forbid();
        return await _service.UpdateAsync(tenantId, id, request, ct) ? NoContent() : NotFound();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || tenantId == Guid.Empty) return Forbid();
        return await _service.DeleteAsync(tenantId, id, ct) ? NoContent() : NotFound();
    }
}
