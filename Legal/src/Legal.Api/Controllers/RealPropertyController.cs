using System.ComponentModel.DataAnnotations;
using Legal.Api.Security;
using Legal.Application.Abstractions.Intelligence;
using Legal.Application.Abstractions.Persistence;
using Legal.Application.Abstractions.Services;
using Legal.Application.Features.Intelligence.Decision;
using Legal.Application.Features.Saas;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Legal.Api.Controllers;

[ApiController]
[Route("api/legal_decision/matters/{matterId:guid}/realproperty")]
[Authorize(Policy = IntelligencePolicies.Search)]
public sealed class RealPropertyController(IRealPropertyRepository repository, IIntelligenceExecutionService executionService) : ControllerBase
{
    private Guid TenantId => AuthenticatedRequestContext.GetTenantId(User) ?? throw new UnauthorizedAccessException("An authenticated tenant context is required.");
    private Guid UserId => AuthenticatedRequestContext.GetUserId(User) ?? throw new UnauthorizedAccessException("An authenticated user context is required.");

    private async Task<IActionResult> ExecuteAsync(Guid matterId, Func<Task<IActionResult>> action, CancellationToken token)
    {
        var (denied, _) = await CapabilityGate.EnforceAsync(executionService, User, JudzCapabilities.LegalDecision, matterId, null, token);
        if (denied is not null) return denied;
        try { return await action(); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (RealPropertyConflictException ex) { return Conflict(new ProblemDetails { Title="Real Property edit conflict",Detail=ex.Message }); }
        catch (ValidationException ex) { return BadRequest(new ProblemDetails { Title = "Real Property validation failed", Detail = ex.Message }); }
    }

    [HttpGet("configuration")]
    public Task<IActionResult> Configuration(Guid matterId, CancellationToken cancellationToken) => ExecuteAsync(matterId,
        async () => Ok(await repository.GetConfigurationAsync(TenantId, matterId, cancellationToken)), cancellationToken);

    [HttpGet]
    public Task<IActionResult> Profile(Guid matterId, CancellationToken cancellationToken) => ExecuteAsync(matterId,
        async () => Ok(await repository.GetProfileAsync(TenantId, matterId, cancellationToken) ?? new RealPropertyProfileDto { MatterId = matterId, TenantId = TenantId }), cancellationToken);

    [HttpGet("history")]
    public Task<IActionResult> History(Guid matterId,CancellationToken cancellationToken) => ExecuteAsync(matterId,
        async()=>Ok(await repository.GetChangesAsync(TenantId,matterId,cancellationToken)),cancellationToken);

    [HttpPut("summary")]
    public Task<IActionResult> SaveSummary(Guid matterId, [FromBody] SaveRealPropertySummaryRequest request, CancellationToken cancellationToken) => ExecuteAsync(matterId,
        async () => { await repository.SaveSummaryAsync(TenantId, UserId, matterId, request, cancellationToken); return NoContent(); }, cancellationToken);

    [HttpPut("records")]
    public Task<IActionResult> SaveRecord(Guid matterId, [FromBody] SaveRealPropertyRecordRequest request, CancellationToken cancellationToken) => ExecuteAsync(matterId,
        async () => Ok(new { RecordId = await repository.SaveRecordAsync(TenantId, UserId, matterId, request, cancellationToken) }), cancellationToken);

    [HttpDelete("records/{recordId:guid}")]
    public Task<IActionResult> DeleteRecord(Guid matterId, Guid recordId, CancellationToken cancellationToken,[FromQuery] string? version=null) => ExecuteAsync(matterId,
        async () => { byte[]? expected=null; if(version is not null){try{expected=Convert.FromBase64String(version);}catch(FormatException){throw new ValidationException("Invalid version token.");}} await repository.DeleteRecordAsync(TenantId, UserId, matterId, recordId, cancellationToken,expected); return NoContent(); }, cancellationToken);
}
