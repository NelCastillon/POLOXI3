using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Agency;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public sealed class BranchesController : ControllerBase
{
    private readonly IBranchService _service;
    public BranchesController(IBranchService service) => _service = service;

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        return item is not null && AuthenticatedRequestContext.HasTenantAccess(User, item.TenantId) ? Ok(item) : NotFound();
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
            ? Ok(await _service.SearchAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken)) : Forbid();

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateBranchRequest request, CancellationToken cancellationToken)
    {
        if (!CanManageBranches || !AuthenticatedRequestContext.HasTenantAccess(User, request.TenantId)) return Forbid();
        var id = await _service.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id }, new { id });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateBranchRequest request, CancellationToken cancellationToken)
    {
        if (!CanManageBranches) return Forbid();
        if (!await OwnsBranchAsync(id, cancellationToken)) return NotFound();
        await _service.UpdateAsync(id, request, cancellationToken);
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (!CanManageBranches) return Forbid();
        if (!await OwnsBranchAsync(id, cancellationToken)) return NotFound();
        await _service.DeleteAsync(id, cancellationToken);
        return NoContent();
    }

    private bool CanManageBranches => User.Identity?.IsAuthenticated == true
        && (AuthenticatedRequestContext.HasIntelligenceAdministratorRole(User) || User.HasClaim("permission", "AGENCY_MANAGE"));

    private async Task<bool> OwnsBranchAsync(Guid id, CancellationToken cancellationToken)
        => await _service.GetByIdAsync(id, cancellationToken) is { } branch
            && AuthenticatedRequestContext.HasTenantAccess(User, branch.TenantId);
}
