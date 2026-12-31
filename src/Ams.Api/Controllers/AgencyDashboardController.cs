using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/agency-dashboard")]
public sealed class AgencyDashboardController : ControllerBase
{
    private readonly IAgencyDashboardService _svc;
    public AgencyDashboardController(IAgencyDashboardService svc) => _svc = svc;

    [HttpGet("overview")]
    public async Task<IActionResult> GetOverview([FromQuery] Guid tenantId, CancellationToken ct)
        => await ReadAsync(tenantId, ct, _svc.GetExecutiveOverviewAsync);

    [HttpGet("kpis")]
    public async Task<IActionResult> GetKpis([FromQuery] Guid tenantId, CancellationToken ct)
        => await ReadAsync(tenantId, ct, _svc.GetKpisAsync);

    [HttpGet("branch-performance")]
    public async Task<IActionResult> GetBranchPerformance([FromQuery] Guid tenantId, CancellationToken ct)
        => await ReadAsync(tenantId, ct, _svc.GetBranchPerformanceAsync);

    [HttpGet("producer-performance")]
    public async Task<IActionResult> GetProducerPerformance([FromQuery] Guid tenantId, CancellationToken ct)
        => await ReadAsync(tenantId, ct, _svc.GetProducerPerformanceAsync);

    [HttpGet("renewal-pipeline")]
    public async Task<IActionResult> GetRenewalPipeline([FromQuery] Guid tenantId, CancellationToken ct)
        => await ReadAsync(tenantId, ct, _svc.GetRenewalPipelineAsync, AgencyDashboardAccess.Renewals);

    [HttpGet("claims-summary")]
    public async Task<IActionResult> GetClaimsSummary([FromQuery] Guid tenantId, CancellationToken ct)
        => await ReadAsync(tenantId, ct, _svc.GetClaimsSummaryAsync, AgencyDashboardAccess.Claims);

    [HttpGet("billing-summary")]
    public async Task<IActionResult> GetBillingSummary([FromQuery] Guid tenantId, CancellationToken ct)
        => await ReadAsync(tenantId, ct, _svc.GetBillingSummaryAsync, AgencyDashboardAccess.Billing);

    private async Task<IActionResult> ReadAsync<T>(Guid tenantId, CancellationToken ct, Func<Guid, CancellationToken, Task<T>> read, string policy = AgencyDashboardAccess.Admin)
    {
        if (User.Identity?.IsAuthenticated != true || AuthenticatedRequestContext.GetUserId(User) is not Guid actor || actor == Guid.Empty)
            return Unauthorized();
        if (!AuthenticatedRequestContext.HasTenantAccess(User, tenantId)) return Forbid();
        if (!AgencyDashboardAccess.Allows(User, policy)) return Forbid();

        return Ok(await read(tenantId, ct));
    }
}
