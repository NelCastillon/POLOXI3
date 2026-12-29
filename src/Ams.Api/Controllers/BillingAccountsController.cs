using Ams.Application.Abstractions.Services;
using Ams.Application.Features.BillingAccounts;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/billing/accounts")]
public sealed class BillingAccountsController : ControllerBase
{
    private readonly IBillingAccountService _service;

    public BillingAccountsController(IBillingAccountService service)
    {
        _service = service;
    }

    [HttpPost("ensure-seed")]
    public async Task<IActionResult> EnsureSeed([FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        if (!CanManage(tenantId)) return Forbid();
        await _service.EnsureSchemaAndSeedAsync(tenantId, cancellationToken);
        return NoContent();
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 250, CancellationToken cancellationToken = default)
        => AuthenticatedRequestContext.CanViewBilling(User, tenantId)
            ? Ok(await _service.SearchAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken)) : Forbid();

    [HttpGet("billing-mode-dashboard")]
    public async Task<IActionResult> GetBillingModeDashboard([FromQuery] Guid tenantId, CancellationToken cancellationToken = default)
        => AuthenticatedRequestContext.CanViewBilling(User, tenantId)
            ? Ok(await _service.GetBillingModeDashboardAsync(tenantId, cancellationToken)) : Forbid();

    [HttpGet("{accountId:guid}")]
    public async Task<IActionResult> GetById(Guid accountId, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(accountId, cancellationToken);
        return item is null || !AuthenticatedRequestContext.CanViewBilling(User, item.TenantId) ? NotFound() : Ok(item);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateBillingAccountRequest request, CancellationToken cancellationToken)
    {
        if (!CanManage(request.TenantId)) return Forbid();
        request.CreatedByUserId = AuthenticatedRequestContext.GetUserId(User);
        var id = await _service.CreateAsync(request, cancellationToken);
        return Ok(id);
    }

    [HttpPut("{accountId:guid}")]
    public async Task<IActionResult> Update(Guid accountId, [FromBody] UpdateBillingAccountRequest request, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(accountId, cancellationToken);
        if (item is null || !CanManage(item.TenantId)) return NotFound();
        request.ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _service.UpdateAsync(accountId, request, cancellationToken);
        return NoContent();
    }

    [HttpDelete("{accountId:guid}")]
    public async Task<IActionResult> Delete(Guid accountId, [FromQuery] Guid? modifiedByUserId, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(accountId, cancellationToken);
        if (item is null || !CanManage(item.TenantId)) return NotFound();
        await _service.DeleteAsync(accountId, AuthenticatedRequestContext.GetUserId(User), cancellationToken);
        return NoContent();
    }

    private bool CanManage(Guid tenantId)
        => AuthenticatedRequestContext.CanManageBilling(User, tenantId)
            && AuthenticatedRequestContext.GetUserId(User) is { } actor && actor != Guid.Empty;
}
