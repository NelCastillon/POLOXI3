using Ams.Application.Abstractions.Services;
using Ams.Application.Features.PolicyCancellations;
using Ams.Api.Security;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize]
[Route("api/policy-cancellations")]
public sealed class PolicyCancellationsController : ControllerBase
{
    private readonly IPolicyCancellationService _service;

    public PolicyCancellationsController(IPolicyCancellationService service) => _service = service;

    [HttpGet("center")]
    public async Task<IActionResult> GetCenter([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => AuthenticatedRequestContext.CanViewPolicy(User, tenantId)
            ? Ok(await _service.GetCenterAsync(tenantId, cancellationToken)) : Forbid();

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetDetail(Guid id, CancellationToken cancellationToken)
    {
        var item = await OwnedDetailAsync(id, cancellationToken, write: false);
        return item is null ? NotFound() : Ok(item);
    }

    private async Task<Ams.Application.Common.Dtos.PolicyCancellationDetailDto?> OwnedDetailAsync(Guid id, CancellationToken cancellationToken, bool write = true)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || tenantId == Guid.Empty) return null;
        if (write ? !AuthenticatedRequestContext.CanManagePolicy(User, tenantId) || AuthenticatedRequestContext.GetUserId(User) is null
                  : !AuthenticatedRequestContext.CanViewPolicy(User, tenantId)) return null;
        var item = await _service.GetDetailAsync(id, cancellationToken);
        return item?.Cancellation.TenantId == tenantId ? item : null;
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreatePolicyCancellationRequest request, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.CanManagePolicy(User, request.TenantId)) return Forbid();
        request.CreatedByUserId = AuthenticatedRequestContext.GetUserId(User);
        if (request.CreatedByUserId is not Guid actor || actor == Guid.Empty) return Forbid();
        request.RequestedByName = User.Identity?.Name ?? actor.ToString();
        return Ok(new { Id = await _service.CreateAsync(request, cancellationToken) });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdatePolicyCancellationRequest request, CancellationToken cancellationToken)
    {
        if (await OwnedDetailAsync(id, cancellationToken) is null) return NotFound();
        request.ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _service.UpdateAsync(id, request, cancellationToken);
        return NoContent();
    }

    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] UpdatePolicyCancellationStatusRequest request, CancellationToken cancellationToken)
    {
        if (await OwnedDetailAsync(id, cancellationToken) is null) return NotFound();
        request.ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User);
        request.CreatedByName = User.Identity?.Name ?? request.ModifiedByUserId.ToString()!;
        await _service.UpdateStatusAsync(id, request, cancellationToken);
        return NoContent();
    }

    [HttpPost("activities")]
    public async Task<IActionResult> AddActivity([FromBody] AddPolicyCancellationActivityRequest request, CancellationToken cancellationToken)
    {
        if (await OwnedDetailAsync(request.CancellationId, cancellationToken) is null) return NotFound();
        request.CreatedByUserId = AuthenticatedRequestContext.GetUserId(User);
        request.CreatedByName = User.Identity?.Name ?? request.CreatedByUserId.ToString()!;
        return Ok(new { Id = await _service.AddActivityAsync(request, cancellationToken) });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Archive(Guid id, [FromQuery] Guid? modifiedByUserId, CancellationToken cancellationToken)
    {
        if (await OwnedDetailAsync(id, cancellationToken) is null) return NotFound();
        await _service.ArchiveAsync(id, AuthenticatedRequestContext.GetUserId(User), cancellationToken);
        return NoContent();
    }
}
