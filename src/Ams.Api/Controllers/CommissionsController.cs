using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Commissions;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public sealed class CommissionsController : ControllerBase
{
    private readonly ICommissionService _service;
    public CommissionsController(ICommissionService service) => _service = service;

    private bool CanRead(Guid tenantId) => AuthenticatedRequestContext.CanViewCommissions(User, tenantId);
    private bool CanWrite(Guid tenantId) => AuthenticatedRequestContext.CanManageCommissions(User, tenantId)
        && AuthenticatedRequestContext.GetUserId(User) is Guid actor && actor != Guid.Empty;

    [HttpGet("payees/{id:guid}")]
    public async Task<IActionResult> GetPayeeById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetPayeeByIdAsync(id, cancellationToken);
        return item is null || !CanRead(item.TenantId) ? NotFound() : Ok(item);
    }

    [HttpGet("payees")]
    public async Task<IActionResult> SearchPayees([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => !CanRead(tenantId) ? Forbid() : Ok(await _service.SearchPayeesAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken));

    [HttpPost("payees")]
    public async Task<IActionResult> CreatePayee([FromBody] CreateCommissionPayeeRequest request, CancellationToken cancellationToken)
        => !CanWrite(request.TenantId) ? Forbid() : Ok(await _service.CreatePayeeAsync(request, cancellationToken));

    [HttpPost("seed")]
    public async Task<IActionResult> EnsureSeed([FromQuery] Guid tenantId, [FromQuery] Guid? createdByUserId = null, CancellationToken cancellationToken = default)
    {
        if (!CanWrite(tenantId)) return Forbid();
        await _service.EnsureSeedAsync(tenantId, AuthenticatedRequestContext.GetUserId(User), cancellationToken);
        return NoContent();
    }

    [HttpPut("payees/{id:guid}")]
    public async Task<IActionResult> UpdatePayee(Guid id, [FromBody] UpdateCommissionPayeeRequest request, CancellationToken cancellationToken)
    {
        if (!CanWrite(request.TenantId)) return Forbid();
        if (id != request.PayeeId) return BadRequest("Payee identity mismatch.");
        await _service.UpdatePayeeAsync(id, request, cancellationToken);
        return NoContent();
    }

    [HttpGet("transactions/{id:guid}")]
    public async Task<IActionResult> GetTransactionById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetTransactionByIdAsync(id, cancellationToken);
        return item is null || !CanRead(item.TenantId) ? NotFound() : Ok(item);
    }

    [HttpGet("transactions")]
    public async Task<IActionResult> SearchTransactions([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => !CanRead(tenantId) ? Forbid() : Ok(await _service.SearchTransactionsAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken));

    [HttpGet("ledger")]
    public async Task<IActionResult> SearchLedger([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken cancellationToken = default)
        => !CanRead(tenantId) ? Forbid() : Ok(await _service.SearchLedgerAsync(tenantId, searchTerm, cancellationToken));

    [HttpGet("ledger/{id:guid}")]
    public async Task<IActionResult> GetLedgerById(Guid id, [FromQuery] Guid tenantId, CancellationToken cancellationToken = default)
    {
        if (!CanRead(tenantId)) return Forbid();
        var item = await _service.GetLedgerByIdAsync(tenantId, id, cancellationToken);
        return item is null ? NotFound() : Ok(item);
    }

    [HttpPost("ledger")]
    public async Task<IActionResult> CreateLedger([FromBody] CreateCommissionLedgerRequest request, CancellationToken cancellationToken)
    {
        if (!CanWrite(request.TenantId)) return Forbid();
        if (request.PaidDate.HasValue || string.Equals(request.Status?.Trim(), "Paid", StringComparison.OrdinalIgnoreCase))
            return Conflict("Use the verified payout workflow to record payment.");
        return Ok(await _service.CreateLedgerAsync(request, cancellationToken));
    }

    [HttpPost("transactions")]
    public async Task<IActionResult> CreateTransaction([FromBody] CreateCommissionTransactionRequest request, CancellationToken cancellationToken)
    {
        if (!CanWrite(request.TenantId)) return Forbid();
        if (request.PayoutId.HasValue || string.Equals(request.StatusCode?.Trim(), "Paid", StringComparison.OrdinalIgnoreCase))
            return Conflict("Use the payout workflow to link and pay commissions.");
        return Ok(await _service.CreateTransactionAsync(request, cancellationToken));
    }

    [HttpPut("transactions/{id:guid}")]
    public async Task<IActionResult> UpdateTransaction(Guid id, [FromBody] UpdateCommissionTransactionRequest request, CancellationToken cancellationToken)
    {
        if (!CanWrite(request.TenantId)) return Forbid();
        if (id != request.TransactionId) return BadRequest("Transaction identity mismatch.");
        if (request.PayoutId.HasValue || string.Equals(request.StatusCode?.Trim(), "Paid", StringComparison.OrdinalIgnoreCase))
            return Conflict("Use the payout workflow to link and pay commissions.");
        await _service.UpdateTransactionAsync(id, request, cancellationToken);
        return NoContent();
    }

    [HttpGet("payouts/{id:guid}")]
    public async Task<IActionResult> GetPayoutById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetPayoutByIdAsync(id, cancellationToken);
        return item is null || !CanRead(item.TenantId) ? NotFound() : Ok(item);
    }

    [HttpGet("payouts")]
    public async Task<IActionResult> SearchPayouts([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => !CanRead(tenantId) ? Forbid() : Ok(await _service.SearchPayoutsAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken));

    [HttpPost("payouts")]
    public async Task<IActionResult> CreatePayout([FromBody] CreateCommissionPayoutRequest request, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.CanManageCommissions(User, request.TenantId) || AuthenticatedRequestContext.GetUserId(User) is not Guid actor || actor == Guid.Empty) return Forbid();
        request.CreatedByUserId = actor;
        try { return Ok(await _service.CreatePayoutAsync(request, cancellationToken)); }
        catch (SqlException ex) when (ex.Number is >= 52720 and <= 52722) { return Conflict(ex.Message); }
    }

    [HttpPut("payouts/{id:guid}")]
    public async Task<IActionResult> UpdatePayout(Guid id, [FromBody] UpdateCommissionPayoutRequest request, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.CanManageCommissions(User, request.TenantId) || AuthenticatedRequestContext.GetUserId(User) is not Guid actor || actor == Guid.Empty) return Forbid();
        if (id != request.PayoutId) return BadRequest("Payout identity mismatch.");
        request.ModifiedByUserId = actor;
        try { await _service.UpdatePayoutAsync(id, request, cancellationToken); }
        catch (SqlException ex) when (ex.Number is >= 52723 and <= 52727) { return Conflict(ex.Message); }
        return NoContent();
    }
}
