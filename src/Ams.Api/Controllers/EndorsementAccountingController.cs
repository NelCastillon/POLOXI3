using System.Security.Claims;
using Ams.Application.Features.Billing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/endorsement-accounting")]
public sealed class EndorsementAccountingController(IEndorsementAccountingRepository repository) : ControllerBase
{
    [HttpGet("chart-accounts")]
    public async Task<IActionResult> ChartAccounts([FromQuery] Guid tenantId, CancellationToken ct)
        => CanAccess(tenantId, false) ? Ok(await repository.GetChartAccountsAsync(tenantId, ct)) : Forbid();

    [HttpGet("options")]
    public async Task<IActionResult> Options([FromQuery] Guid tenantId, CancellationToken ct)
        => CanAccess(tenantId, false) ? Ok(await repository.GetOptionsAsync(tenantId, ct)) : Forbid();

    [HttpPut("options/{optionId:guid}")]
    public async Task<IActionResult> UpdateOption(Guid optionId, UpdateEndorsementAccountingOptionRequest request, CancellationToken ct)
    {
        if (!CanAccess(request.TenantId, true)) return Forbid();
        try { await repository.UpdateOptionAsync(optionId, request, Actor(), ct); return NoContent(); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is >= 52530 and <= 52543) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpGet("credits")]
    public async Task<IActionResult> Credits([FromQuery] Guid tenantId, CancellationToken ct)
        => CanAccess(tenantId, false) ? Ok(await repository.GetCreditsAsync(tenantId, ct)) : Forbid();

    [HttpGet("credits/{creditId:guid}/targets")]
    public async Task<IActionResult> Targets(Guid creditId, [FromQuery] Guid tenantId, CancellationToken ct)
        => CanAccess(tenantId, false) ? Ok(await repository.GetTargetsAsync(tenantId, creditId, ct)) : Forbid();

    [HttpGet("credits/{creditId:guid}/allocations")]
    public async Task<IActionResult> Allocations(Guid creditId, [FromQuery] Guid tenantId, CancellationToken ct)
        => CanAccess(tenantId, false) ? Ok(await repository.GetAllocationsAsync(tenantId, creditId, ct)) : Forbid();

    [HttpPost("credits/{creditId:guid}/allocations")]
    public async Task<IActionResult> Allocate(Guid creditId, AllocateEndorsementCreditRequest request, CancellationToken ct)
    {
        if (!CanAccess(request.TenantId, true)) return Forbid();
        try { await repository.AllocateAsync(creditId, request, Actor(), ct); return NoContent(); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is >= 52530 and <= 52543) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("credits/{creditId:guid}/allocations/{allocationId:guid}/reverse")]
    public async Task<IActionResult> Reverse(Guid creditId, Guid allocationId, [FromQuery] Guid tenantId, CancellationToken ct)
    {
        if (!CanAccess(tenantId, true)) return Forbid();
        try { await repository.ReverseAsync(tenantId, creditId, allocationId, Actor(), ct); return NoContent(); }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is >= 52530 and <= 52543) { return BadRequest(new { message = ex.Message }); }
    }

    private bool CanAccess(Guid tenantId, bool manage)
    {
        var claim = User.FindFirstValue("tenant_id") ?? User.FindFirstValue("tenantId") ?? User.FindFirstValue("TenantId");
        return tenantId != Guid.Empty && Guid.TryParse(claim, out var authenticatedTenant) && authenticatedTenant == tenantId
            && (User.HasClaim("permission", manage ? "ACCOUNTING_MANAGE" : "ACCOUNTING_VIEW") || User.HasClaim("permission", "NAV_ALL") || User.IsInRole("SYSTEM_ADMIN") || User.IsInRole("TENANT_ADMIN") || User.Identity?.AuthenticationType == "Development");
    }

    private Guid? Actor()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("user_id") ?? User.FindFirstValue("userId") ?? User.FindFirstValue("UserId");
        return Guid.TryParse(claim, out var id) ? id : null;
    }
}
