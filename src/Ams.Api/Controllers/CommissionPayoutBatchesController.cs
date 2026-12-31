using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Commissions;
using Microsoft.AspNetCore.Mvc;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.SqlClient;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/commissions/payout-batches")]
public sealed class CommissionPayoutBatchesController : ControllerBase
{
    private readonly ICommissionPayoutBatchService _service;

    public CommissionPayoutBatchesController(ICommissionPayoutBatchService service)
    {
        _service = service;
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        return item is null || !AuthenticatedRequestContext.CanViewCommissions(User, item.TenantId) ? NotFound() : Ok(item);
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] string? statusCode = null, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
    {
        if (!AuthenticatedRequestContext.CanViewCommissions(User, tenantId)) return Forbid();
        var result = await _service.SearchAsync(tenantId, searchTerm, statusCode, pageNumber, pageSize, cancellationToken);
        return Ok(result);
    }

    [HttpPost("seed")]
    public async Task<IActionResult> EnsureSeed([FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.CanManageCommissions(User, tenantId)) return Forbid();
        await _service.EnsureSeedAsync(tenantId, cancellationToken);
        return NoContent();
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateCommissionPayoutBatchRequest request, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.CanManageCommissions(User, request.TenantId) || AuthenticatedRequestContext.GetUserId(User) is not Guid actor || actor == Guid.Empty) return Forbid();
        request.CreatedByUserId = actor;
        try { return Ok(await _service.CreateAsync(request, cancellationToken)); }
        catch (SqlException ex) when (ex.Number is 52745 or 52746) { return Conflict(ex.Message); }
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateCommissionPayoutBatchRequest request, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.CanManageCommissions(User, request.TenantId) || AuthenticatedRequestContext.GetUserId(User) is not Guid actor || actor == Guid.Empty) return Forbid();
        if (request.PayoutBatchId != id) return BadRequest("Batch identity mismatch.");
        request.ModifiedByUserId = actor;
        try { await _service.UpdateAsync(id, request, cancellationToken); }
        catch (SqlException ex) when (ex.Number is 52745 or 52747) { return Conflict(ex.Message); }
        return NoContent();
    }
}
