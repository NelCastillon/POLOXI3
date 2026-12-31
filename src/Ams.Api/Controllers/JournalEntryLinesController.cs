using Ams.Application.Abstractions.Services;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/finance/journal-entry-lines")]
public sealed class JournalEntryLinesController : ControllerBase
{
    private readonly IJournalEntryLineService _service;
    private readonly IFinanceService _finance;
    public JournalEntryLinesController(IJournalEntryLineService service, IFinanceService finance) { _service = service; _finance = finance; }

    private bool CanRead(Guid tenantId) => User.Identity?.IsAuthenticated == true
        && AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
        && AuthenticatedRequestContext.GetGrantedPermissions(User).Any(x => x is "NAV_ALL" or "FINANCE_MANAGE" or "FINANCE_VIEW");

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        return item is null || !CanRead(item.TenantId) ? NotFound() : Ok(item);
    }

    [HttpGet]
    public async Task<IActionResult> GetByJournalEntry([FromQuery] Guid journalEntryId, CancellationToken cancellationToken)
    {
        var journal = await _finance.GetJournalEntryByIdAsync(journalEntryId,cancellationToken);
        if (journal is null || !CanRead(journal.TenantId)) return NotFound();
        var lines = await _service.GetByJournalEntryIdAsync(journalEntryId, cancellationToken);
        if (lines.Any(x => x.TenantId != journal.TenantId || x.JournalEntryId != journalEntryId)) return NotFound();
        return Ok(lines);
    }
}
