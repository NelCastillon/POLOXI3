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

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        return item is null || !AuthenticatedRequestContext.HasTenantAccess(User,item.TenantId) ? NotFound() : Ok(item);
    }

    [HttpGet]
    public async Task<IActionResult> GetByJournalEntry([FromQuery] Guid journalEntryId, CancellationToken cancellationToken)
    {
        var journal = await _finance.GetJournalEntryByIdAsync(journalEntryId,cancellationToken);
        if (journal is null || !AuthenticatedRequestContext.HasTenantAccess(User,journal.TenantId)) return NotFound();
        return Ok(await _service.GetByJournalEntryIdAsync(journalEntryId, cancellationToken));
    }
}
