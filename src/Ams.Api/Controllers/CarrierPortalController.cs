using Ams.Api.Security;
using Ams.Application.Features.Carriers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace Ams.Api.Controllers;

[ApiController, Authorize, Route("api/carriers/portal"), ResponseCache(NoStore=true, Location=ResponseCacheLocation.None)]
public sealed class CarrierPortalController(ICarrierPortalRepository repository) : ControllerBase
{
    [HttpGet]
    public Task<IActionResult> Read(CancellationToken ct) => Execute(async (t,a) => Ok(await repository.ReadAsync(t,a,ct)));

    [HttpGet("submissions/{submission:guid}/markets/{market:guid}/{carrier:guid}")]
    public async Task<IActionResult> MarketLinks(Guid submission, Guid market, Guid carrier, CancellationToken ct)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenant || tenant==Guid.Empty ||
            AuthenticatedRequestContext.GetUserId(User) is not Guid actor || actor==Guid.Empty ||
            !(User.IsInRole("TENANT_ADMIN") || User.HasClaim("permission","SUBMISSION_VIEW"))) return Forbid();
        try { return Ok(await repository.MarketLinksAsync(tenant,actor,submission,market,carrier,ct)); }
        catch (SqlException ex) when (ex.Number==53501) { return Forbid(); }
    }

    [HttpGet("{carrier:guid}/events")]
    public Task<IActionResult> Events(Guid carrier,CancellationToken ct) => Execute(async (t,a) => Ok(await repository.HistoryAsync(t,a,carrier,ct)));

    [HttpPost("{carrier:guid}/links")]
    public Task<IActionResult> RequestLink(Guid carrier,CarrierLinkRequest request,CancellationToken ct) => Execute(async (t,a) =>
    {
        await repository.RequestAsync(t,a,carrier,request,ct);
        return NoContent();
    });

    [HttpPost("links/{link:guid}/verify")]
    public Task<IActionResult> Verify(Guid link,CancellationToken ct) => Change(link,false,ct);

    [HttpDelete("links/{link:guid}")]
    public Task<IActionResult> Retire(Guid link,CancellationToken ct) => Change(link,true,ct);

    private Task<IActionResult> Change(Guid link,bool retire,CancellationToken ct) => Execute(async (t,a) =>
    {
        await repository.ChangeAsync(t,a,link,retire,ct);
        return NoContent();
    });

    [HttpGet("links/{link:guid}/launch")]
    public Task<IActionResult> Launch(Guid link,CancellationToken ct) => Execute(async (t,a) =>
        await repository.LaunchAsync(t,a,link,ct) is { } url ? Ok(new { url }) : Conflict("Destination is not approved or is no longer active."));

    private async Task<IActionResult> Execute(Func<Guid,Guid,Task<IActionResult>> action)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenant || tenant==Guid.Empty ||
            AuthenticatedRequestContext.GetUserId(User) is not Guid actor || actor==Guid.Empty ||
            !(User.IsInRole("TENANT_ADMIN") || User.HasClaim("permission","CARRIER_CONFIG_MANAGE"))) return Forbid();
        try { return await action(tenant,actor); }
        catch (SqlException ex) when (ex.Number==53501) { return Forbid(); }
        catch (SqlException ex) when (ex.Number is 53502 or 2601 or 2627) { return Conflict("Refresh the carrier. Only one current link per type is allowed and approval requires a different authorized reviewer."); }
        catch (ArgumentException ex) { return BadRequest(ex.Message); }
    }
}