using System.ComponentModel.DataAnnotations;
using System.Data;
using Ams.Api.Security;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.PolicyLifecycle;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/policies/{policyId:guid}/schedules")]
public sealed class PolicySchedulesController(IPolicyScheduleRepository repository) : ControllerBase
{
    [HttpPost("import")]
    public async Task<IActionResult> Import(Guid policyId, [FromBody] PolicyScheduleImportRequest request, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.CanManagePolicy(User, request.TenantId)) return Forbid();
        if (request.PolicyId != policyId) return BadRequest(new { message = "The request policy must match the route." });
        try { return Ok(new { count = await repository.ImportAsync(request, AuthenticatedRequestContext.GetUserId(User), cancellationToken) }); }
        catch (ValidationException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }
    [HttpGet]
    public async Task<IActionResult> Get(Guid policyId, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.CanViewPolicy(User, tenantId)) return Forbid();
        var result = await repository.GetAsync(tenantId, policyId, cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpPost("locations")]
    public Task<IActionResult> SaveLocation(Guid policyId, [FromBody] PolicyLocationRecord request, CancellationToken cancellationToken)
        => Save(policyId, request, actor => repository.SaveLocationAsync(request, actor, cancellationToken));

    [HttpPost("reinsurance")]
    public Task<IActionResult> SaveReinsurance(Guid policyId, [FromBody] PolicyReinsuranceRecord request, CancellationToken cancellationToken)
        => Save(policyId, request, actor => repository.SaveReinsuranceAsync(request, actor, cancellationToken));

    private async Task<IActionResult> Save(Guid policyId, PolicyScheduleRecord request, Func<Guid?, Task<Guid>> save)
    {
        if (!AuthenticatedRequestContext.CanManagePolicy(User, request.TenantId)) return Forbid();
        if (request.PolicyId != policyId) return BadRequest(new { message = "The request policy must match the route." });
        try { return Ok(new { id = await save(AuthenticatedRequestContext.GetUserId(User)) }); }
        catch (ValidationException ex) { return BadRequest(new { message = ex.Message }); }
        catch (DBConcurrencyException ex) { return Conflict(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("locations/{id:guid}/remove")]
    public Task<IActionResult> RemoveLocation(Guid policyId, Guid id, [FromBody] DeletePolicyScheduleRequest request, CancellationToken cancellationToken)
        => Remove(policyId, id, false, request, cancellationToken);

    [HttpPost("reinsurance/{id:guid}/remove")]
    public Task<IActionResult> RemoveReinsurance(Guid policyId, Guid id, [FromBody] DeletePolicyScheduleRequest request, CancellationToken cancellationToken)
        => Remove(policyId, id, true, request, cancellationToken);

    private async Task<IActionResult> Remove(Guid policyId, Guid id, bool reinsurance, DeletePolicyScheduleRequest request, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.CanManagePolicy(User, request.TenantId)) return Forbid();
        if (request.PolicyId != policyId) return BadRequest(new { message = "The request policy must match the route." });
        try { await repository.DeleteAsync(id, reinsurance, request, AuthenticatedRequestContext.GetUserId(User), cancellationToken); return NoContent(); }
        catch (ValidationException ex) { return BadRequest(new { message = ex.Message }); }
        catch (DBConcurrencyException ex) { return Conflict(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }
}
