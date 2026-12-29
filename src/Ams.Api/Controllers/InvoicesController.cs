using Ams.Application.Abstractions.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Ams.Api.Security;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public sealed class InvoicesController : ControllerBase
{
    private readonly IInvoiceService _service;

    public InvoicesController(IInvoiceService service)
    {
        _service = service;
    }


    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        return item is null || !AuthenticatedRequestContext.HasTenantAccess(User, item.TenantId) ? NotFound() : Ok(item);
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
    {
        if (!AuthenticatedRequestContext.HasTenantAccess(User, tenantId)) return Forbid();
        var result = await _service.SearchAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken);
        return Ok(result);
    }

    [HttpPost("{id:guid}/issue")]
    public Task<IActionResult> Issue(Guid id, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => Transition(id, tenantId, false, cancellationToken);

    [HttpPost("{id:guid}/void")]
    public Task<IActionResult> Void(Guid id, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => Transition(id, tenantId, true, cancellationToken);

    private async Task<IActionResult> Transition(Guid id, Guid tenantId, bool voidInvoice, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.HasTenantAccess(User, tenantId) || !AuthenticatedRequestContext.GetGrantedPermissions(User).Any(x => x is "NAV_ALL" or "BILLING_MANAGE" or "FINANCE_MANAGE")) return Forbid();
        await _service.TransitionAsync(id, tenantId, voidInvoice, AuthenticatedRequestContext.GetUserId(User), cancellationToken);
        return NoContent();
    }
}
