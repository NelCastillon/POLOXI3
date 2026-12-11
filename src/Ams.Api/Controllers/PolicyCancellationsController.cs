using Ams.Application.Abstractions.Services;
using Ams.Application.Features.PolicyCancellations;
using Ams.Api.Security;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Route("api/policy-cancellations")]
public sealed class PolicyCancellationsController : ControllerBase
{
    private readonly IPolicyCancellationService _service;

    public PolicyCancellationsController(IPolicyCancellationService service) => _service = service;

    [HttpGet("center")]
    public async Task<IActionResult> GetCenter([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => Ok(await _service.GetCenterAsync(tenantId, cancellationToken));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetDetail(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetDetailAsync(id, cancellationToken);
        return item is null ? NotFound() : Ok(item);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreatePolicyCancellationRequest request, CancellationToken cancellationToken)
    {
        request.CreatedByUserId = AuthenticatedRequestContext.GetUserId(User);
        return Ok(new { Id = await _service.CreateAsync(request, cancellationToken) });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdatePolicyCancellationRequest request, CancellationToken cancellationToken)
    {
        request.ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _service.UpdateAsync(id, request, cancellationToken);
        return NoContent();
    }

    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] UpdatePolicyCancellationStatusRequest request, CancellationToken cancellationToken)
    {
        request.ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _service.UpdateStatusAsync(id, request, cancellationToken);
        return NoContent();
    }

    [HttpPost("activities")]
    public async Task<IActionResult> AddActivity([FromBody] AddPolicyCancellationActivityRequest request, CancellationToken cancellationToken)
    {
        request.CreatedByUserId = AuthenticatedRequestContext.GetUserId(User);
        return Ok(new { Id = await _service.AddActivityAsync(request, cancellationToken) });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Archive(Guid id, [FromQuery] Guid? modifiedByUserId, CancellationToken cancellationToken)
    {
        await _service.ArchiveAsync(id, AuthenticatedRequestContext.GetUserId(User), cancellationToken);
        return NoContent();
    }
}
