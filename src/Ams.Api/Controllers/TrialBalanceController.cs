using Ams.Application.Abstractions.Services;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/finance/trial-balance")]
public sealed class TrialBalanceController : ControllerBase
{
    private readonly ITrialBalanceSnapshotService _service;
    public TrialBalanceController(ITrialBalanceSnapshotService service) => _service = service;

    private bool CanAccess(Guid tenantId, bool write = false) => User.Identity?.IsAuthenticated == true
        && AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
        && AuthenticatedRequestContext.GetGrantedPermissions(User).Any(p => p is "NAV_ALL" or "FINANCE_MANAGE" || (!write && p == "FINANCE_VIEW"));

    [HttpGet("sources")]
    public async Task<IActionResult> Sources(Guid tenantId, CancellationToken cancellationToken)
    {
        if (!CanAccess(tenantId)) return Forbid();
        return Ok(await _service.SourcesAsync(tenantId, AuthenticatedRequestContext.CanViewCommissions(User, tenantId), cancellationToken));
    }

    [HttpPost("capture")]
    public async Task<IActionResult> Capture(Guid tenantId, CancellationToken cancellationToken)
    {
        if (!CanAccess(tenantId, true) || AuthenticatedRequestContext.GetUserId(User) is not Guid actor || actor == Guid.Empty) return Forbid();
        try { return Ok(await _service.CaptureAsync(tenantId, actor, cancellationToken)); }
        catch (InvalidOperationException ex) { return Problem(statusCode: 409, detail: ex.Message); }
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || !CanAccess(tenantId)) return Forbid();
        var item = await _service.GetByIdAsync(id, cancellationToken);
        return item?.TenantId == tenantId ? Ok(item) : NotFound();
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => !CanAccess(tenantId) ? Forbid() : Ok(await _service.SearchAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken));
}
