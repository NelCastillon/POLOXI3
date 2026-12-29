using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Finance;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/finance/ap-payments")]
public sealed class ApPaymentsController : ControllerBase
{
    private readonly IApPaymentService _service;
    public ApPaymentsController(IApPaymentService service) => _service = service;

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var tenantId = AuthenticatedRequestContext.GetTenantId(User);
        if (!tenantId.HasValue || !CanAccess(tenantId.Value, false)) return Forbid();
        var item = await _service.GetByIdAsync(id, cancellationToken);
        return item is null || !AuthenticatedRequestContext.HasTenantAccess(User, item.TenantId) ? NotFound() : Ok(item);
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => !CanAccess(tenantId, false) ? Forbid() : Ok(await _service.SearchAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken));

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateApPaymentRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, true)) return Forbid();
        request.CreatedByUserId = AuthenticatedRequestContext.GetUserId(User);
        return Ok(await _service.CreateAsync(request, cancellationToken));
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateApPaymentRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, true)) return Forbid();
        if (id != request.ApPaymentId) return BadRequest("Route and AP payment IDs must match.");
        var item = await _service.GetByIdAsync(id, cancellationToken);
        if (item is null || item.TenantId != request.TenantId) return NotFound();
        request.ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _service.UpdateAsync(id, request, cancellationToken);
        return NoContent();
    }

    private bool CanAccess(Guid tenantId, bool write)
        => User.Identity?.IsAuthenticated == true && AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
            && AuthenticatedRequestContext.GetGrantedPermissions(User).Any(permission => permission == "NAV_ALL"
                || permission == "FINANCE_MANAGE" || permission == "BILLING_MANAGE" || (!write && (permission == "FINANCE_VIEW" || permission == "BILLING_VIEW")));
}
