using Ams.Application.Abstractions.Services;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/finance/accounting-periods")]
public sealed class AccountingPeriodsController : ControllerBase
{
    private readonly IAccountingPeriodService _service;
    public AccountingPeriodsController(IAccountingPeriodService service) => _service = service;

    private bool CanRead(Guid tenantId) => AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
        && (AuthenticatedRequestContext.CanViewBilling(User, tenantId)
            || AuthenticatedRequestContext.GetGrantedPermissions(User).Any(p => p is "NAV_ALL" or "FINANCE_MANAGE" or "FINANCE_VIEW"));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        return item is null || !CanRead(item.TenantId) ? NotFound() : Ok(item);
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => !CanRead(tenantId) ? Forbid() : Ok(await _service.SearchAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken));
}
