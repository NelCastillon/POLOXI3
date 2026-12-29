using Ams.Application.Abstractions.Persistence;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/commissions/finance")]
public sealed class CommissionFinanceController(ICommissionFinanceRepository repository) : ControllerBase
{
    [HttpGet("options")]
    public async Task<IActionResult> GetOptions([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => AuthenticatedRequestContext.CanViewCommissions(User, tenantId)
            ? Ok(await repository.GetOptionsAsync(tenantId, cancellationToken)) : Forbid();

    [HttpGet("ledger/{ledgerId:guid}/links")]
    public async Task<IActionResult> GetLedgerLinks(Guid ledgerId, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => AuthenticatedRequestContext.CanViewCommissions(User, tenantId)
            ? Ok(await repository.GetLedgerLinksAsync(tenantId, ledgerId, cancellationToken)) : Forbid();
}
