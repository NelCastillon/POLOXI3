using Ams.Api.Security;
using Ams.Application.Features.Carriers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace Ams.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/carriers/integrity")]
public sealed class CarrierIntegrityController(ICarrierIntegrityRepository repository) : ControllerBase
{
    [HttpGet]
    public Task<IActionResult> Read(CancellationToken ct) => Execute(async (tenant, actor) =>
        Ok(await repository.ReadAsync(tenant, actor, ct)));

    [HttpPost("requests")]
    public Task<IActionResult> Submit(CarrierReviewRequest request, CancellationToken ct) => Execute(async (tenant, actor) =>
        Ok(await repository.SubmitAsync(tenant, actor, request, ct)));

    [HttpPost("requests/{id:guid}/decision")]
    public Task<IActionResult> Decide(Guid id, CarrierReviewDecision decision, CancellationToken ct) => Execute(async (tenant, actor) =>
    {
        await repository.DecideAsync(tenant, actor, id, decision, ct);
        return NoContent();
    });

    private async Task<IActionResult> Execute(Func<Guid, Guid, Task<IActionResult>> action)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenant || tenant == Guid.Empty ||
            AuthenticatedRequestContext.GetUserId(User) is not Guid actor || actor == Guid.Empty ||
            !(User.IsInRole("TENANT_ADMIN") || User.HasClaim("permission", "CARRIER_CONFIG_MANAGE"))) return Forbid();
        try { return await action(tenant, actor); }
        catch (SqlException ex) when (ex.Number == 53501) { return Forbid(); }
        catch (SqlException ex) when (ex.Number == 53502) { return Conflict(new { message = ex.Message }); }
        catch (SqlException ex) when (ex.Number is 1205 or 2601 or 2627) { return Conflict(new { message = "Concurrent change. Refresh and review the current evidence." }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }
}
