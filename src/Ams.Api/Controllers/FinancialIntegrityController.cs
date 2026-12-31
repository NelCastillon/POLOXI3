using Ams.Api.Security;
using Ams.Application.Features.Finance;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace Ams.Api.Controllers;

[ApiController, Authorize, Route("api/finance/integrity")]
public sealed class FinancialIntegrityController(IFinancialIntegrityRepository repository) : ControllerBase
{
    [HttpGet]
    public Task<IActionResult> Read(CancellationToken ct) => Execute(async (tenant, actor) => Ok(await repository.ReadAsync(tenant, actor, ct)));

    [HttpPost("requests")]
    public Task<IActionResult> Submit(FinancialReviewRequest request, CancellationToken ct) => Execute(async (tenant, actor) =>
        Ok(await repository.SubmitAsync(tenant, actor, request, ct)));

    [HttpPost("requests/{id:guid}/decision")]
    public Task<IActionResult> Decide(Guid id, FinancialDecision decision, CancellationToken ct) => Execute(async (tenant, actor) =>
        Ok(await repository.DecideAsync(tenant, actor, id, decision, ct)), true);

    private async Task<IActionResult> Execute(Func<Guid, Guid, Task<IActionResult>> action, bool decision = false)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenant || tenant == Guid.Empty ||
            AuthenticatedRequestContext.GetUserId(User) is not Guid actor || actor == Guid.Empty ||
            !AuthenticatedRequestContext.HasTenantAccess(User, tenant)) return Forbid();
        if (!User.IsInRole("TENANT_ADMIN") && (!User.IsInRole("ACCOUNTING") || !User.HasClaim("permission", "FINANCE_VIEW") ||
            !User.HasClaim("permission", "BILLING_VIEW") || !User.HasClaim("permission", "COMMISSION_VIEW") ||
            (decision && !User.HasClaim("permission", "FINANCE_MANAGE")))) return Forbid();
        try { return await action(tenant, actor); }
        catch (SqlException ex) when (ex.Number == 53601) { return Forbid(); }
        catch (SqlException ex) when (ex.Number == 53602) { return Conflict(new { message = ex.Message }); }
        catch (SqlException ex) when (ex.Number is 1205 or 2601 or 2627) { return Conflict(new { message = "Concurrent change. Refresh the queue." }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }
}
