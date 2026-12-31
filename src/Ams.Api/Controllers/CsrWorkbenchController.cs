using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController, Authorize]
[Route("api/workbench/csr")]
public sealed class CsrWorkbenchController : ControllerBase
{
    private readonly ICsrWorkbenchService _service;

    public CsrWorkbenchController(ICsrWorkbenchService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> Get(
        [FromQuery] Guid tenantId,
        [FromQuery] bool teamScope = false,
        [FromQuery] Guid? branchId = null,
        [FromQuery] Guid? teamId = null,
        CancellationToken cancellationToken = default)
    {
        if (!AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
            || AuthenticatedRequestContext.GetUserId(User) is not Guid userId || userId == Guid.Empty) return Forbid();

        var canViewAllTeams = User.IsInRole("TENANT_ADMIN") || User.IsInRole("SYSTEM_ADMIN");
        var result = await _service.GetWorkbenchAsync(tenantId, userId, teamScope, canViewAllTeams, branchId, teamId, cancellationToken);
        return Ok(result);
    }
}
