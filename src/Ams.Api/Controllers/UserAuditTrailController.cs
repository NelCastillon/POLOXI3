using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Audit;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/user-audit-trail")]
public sealed class UserAuditTrailController : ControllerBase
{
    private readonly IUserAuditTrailService _service;

    public UserAuditTrailController(IUserAuditTrailService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] SearchUserAuditTrailRequest request, CancellationToken cancellationToken = default)
    {
        if (!CanRead(request.TenantId)) return Forbid();
        var result = await _service.SearchAsync(request, cancellationToken);
        return Ok(result);
    }

    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary(
        [FromQuery] Guid tenantId,
        [FromQuery] DateTime? fromDateUtc = null,
        [FromQuery] DateTime? toDateUtc = null,
        CancellationToken cancellationToken = default)
    {
        if (!CanRead(tenantId)) return Forbid();
        var result = await _service.GetSummaryAsync(tenantId, fromDateUtc, toDateUtc, cancellationToken);
        return Ok(result);
    }

    [HttpGet("action-types")]
    public async Task<IActionResult> GetActionTypes([FromQuery] Guid tenantId, CancellationToken cancellationToken = default)
    {
        if (!CanRead(tenantId)) return Forbid();
        var result = await _service.GetActionTypesAsync(tenantId, cancellationToken);
        return Ok(result);
    }

    [HttpGet("{auditTrailId:guid}")]
    public async Task<IActionResult> GetById(Guid auditTrailId, [FromQuery] Guid tenantId, CancellationToken cancellationToken = default)
    {
        if (!CanRead(tenantId)) return Forbid();
        var item = await _service.GetByIdAsync(tenantId, auditTrailId, cancellationToken);
        return item is null ? NotFound() : Ok(item);
    }

    private bool CanRead(Guid tenantId) => User.Identity?.IsAuthenticated == true
        && AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
        && (AuthenticatedRequestContext.HasIntelligenceAdministratorRole(User) || User.HasClaim("permission", "AUDIT_VIEW"));
}
