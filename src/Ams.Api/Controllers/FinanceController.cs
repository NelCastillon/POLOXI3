using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Finance;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public sealed class FinanceController : ControllerBase
{
    private readonly IFinanceService _service;
    public FinanceController(IFinanceService service) => _service = service;

    private bool CanAccess(Guid tenantId, bool write = false) => User.Identity?.IsAuthenticated == true
        && AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
        && AuthenticatedRequestContext.GetGrantedPermissions(User).Any(x => x is "NAV_ALL" or "FINANCE_MANAGE" || (!write && x == "FINANCE_VIEW"));

    // ── GL Accounts ──────────────────────────────────────────────
    [HttpGet("glaccounts/{id:guid}")]
    public async Task<IActionResult> GetGLAccountById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetGLAccountByIdAsync(id, cancellationToken);
        return item is null || !CanAccess(item.TenantId) ? NotFound() : Ok(item);
    }

    [HttpGet("glaccounts")]
    public async Task<IActionResult> SearchGLAccounts([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => !CanAccess(tenantId) ? Forbid() : Ok(await _service.SearchGLAccountsAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken));

    [HttpPost("glaccounts")]
    public async Task<IActionResult> CreateGLAccount([FromBody] CreateGLAccountRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, true)) return Forbid();
        request.CreatedByUserId = AuthenticatedRequestContext.GetUserId(User);
        return Ok(await _service.CreateGLAccountAsync(request, cancellationToken));
    }

    [HttpPut("glaccounts/{id:guid}")]
    public async Task<IActionResult> UpdateGLAccount(Guid id, [FromBody] UpdateGLAccountRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, true)) return Forbid();
        if (id != request.GLAccountId) return BadRequest("Route and GL account IDs must match.");
        var existing = await _service.GetGLAccountByIdAsync(id, cancellationToken);
        if (existing is null || existing.TenantId != request.TenantId) return NotFound();
        request.ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _service.UpdateGLAccountAsync(id, request, cancellationToken);
        return NoContent();
    }

    // ── Journal Entries ──────────────────────────────────────────
    [HttpGet("journalentries/{id:guid}")]
    public async Task<IActionResult> GetJournalEntryById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetJournalEntryByIdAsync(id, cancellationToken);
        return item is null || !CanAccess(item.TenantId) ? NotFound() : Ok(item);
    }

    [HttpGet("journalentries")]
    public async Task<IActionResult> SearchJournalEntries([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => !CanAccess(tenantId) ? Forbid() : Ok(await _service.SearchJournalEntriesAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken));

    [HttpPost("journalentries")]
    public async Task<IActionResult> CreateJournalEntry([FromBody] CreateJournalEntryRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, true)) return Forbid();
        request.CreatedByUserId = AuthenticatedRequestContext.GetUserId(User);
        return Ok(await _service.CreateJournalEntryAsync(request, cancellationToken));
    }

    [HttpPut("journalentries/{id:guid}")]
    public async Task<IActionResult> UpdateJournalEntry(Guid id, [FromBody] UpdateJournalEntryRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, true)) return Forbid();
        if (id != request.JournalEntryId) return BadRequest("Route and journal IDs must match.");
        request.ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _service.UpdateJournalEntryAsync(id, request, cancellationToken);
        return NoContent();
    }

    [HttpPost("journalentries/{id:guid}/reverse")]
    public async Task<IActionResult> ReverseJournalEntry(Guid id, [FromBody] ReverseJournalEntryRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, true)) return Forbid();
        request.ActorUserId = AuthenticatedRequestContext.GetUserId(User);
        return Ok(await _service.ReverseJournalEntryAsync(id, request, cancellationToken));
    }

    [HttpPost("accounting-periods/open-next")]
    public async Task<IActionResult> OpenNextMonth([FromQuery] Guid tenantId, [FromQuery] DateOnly expectedStart, CancellationToken cancellationToken)
    {
        if (!CanAccess(tenantId, true) || AuthenticatedRequestContext.GetUserId(User) is not Guid actor || actor == Guid.Empty) return Forbid();
        if (expectedStart == default) return BadRequest("Confirm the next month first.");
        try { return Ok(await _service.OpenNextMonthAsync(tenantId, actor, expectedStart, cancellationToken)); }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is >= 52750 and <= 52752 or 52716) { return Conflict(ex.Message); }
    }

    [HttpPost("accounting-periods")]
    public async Task<IActionResult> CreateAccountingPeriod([FromBody] CreateAccountingPeriodRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, true)) return Forbid();
        request.CreatedByUserId = AuthenticatedRequestContext.GetUserId(User);
        return Ok(await _service.CreateAccountingPeriodAsync(request, cancellationToken));
    }

    [HttpPut("accounting-periods/{id:guid}")]
    public async Task<IActionResult> UpdateAccountingPeriod(Guid id, [FromBody] UpdateAccountingPeriodRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, true)) return Forbid();
        if (id != request.AccountingPeriodId) return BadRequest("Route and accounting period IDs must match.");
        var existing = await _service.GetAccountingPeriodByIdAsync(id, cancellationToken);
        if (existing is null || existing.TenantId != request.TenantId) return NotFound();
        request.ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _service.UpdateAccountingPeriodAsync(id, request, cancellationToken);
        return NoContent();
    }

    // ── Bank Reconciliation ──────────────────────────────────────
    [HttpGet("bank-reconciliation/{id:guid}")]
    public async Task<IActionResult> GetBankReconciliationById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetBankReconciliationByIdAsync(id, cancellationToken);
        return item is null || !CanAccess(item.TenantId) ? NotFound() : Ok(item);
    }

    [HttpGet("bank-reconciliation")]
    public async Task<IActionResult> SearchBankReconciliations([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => !CanAccess(tenantId) ? Forbid() : Ok(await _service.SearchBankReconciliationsAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken));

    [HttpPost("bank-reconciliation")]
    public async Task<IActionResult> CreateBankReconciliation([FromBody] CreateBankReconciliationRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, true)) return Forbid();
        request.CreatedByUserId = AuthenticatedRequestContext.GetUserId(User);
        return Ok(await _service.CreateBankReconciliationAsync(request, cancellationToken));
    }

    [HttpPut("bank-reconciliation/{id:guid}")]
    public async Task<IActionResult> UpdateBankReconciliation(Guid id, [FromBody] UpdateBankReconciliationRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, true)) return Forbid();
        if (id != request.BankReconciliationId) return BadRequest("Route and bank reconciliation IDs must match.");
        var existing = await _service.GetBankReconciliationByIdAsync(id, cancellationToken);
        if (existing is null || existing.TenantId != request.TenantId) return NotFound();
        request.ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _service.UpdateBankReconciliationAsync(id, request, cancellationToken);
        return NoContent();
    }
}
