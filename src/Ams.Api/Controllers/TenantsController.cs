using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Tenants;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize(Policy = "PlatformAdmin")]
[Route("api/[controller]")]
public sealed class TenantsController : ControllerBase
{
    private readonly ITenantService _service;
    public TenantsController(ITenantService service) => _service = service;

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        return item is null ? NotFound() : Ok(item);
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => Ok(await _service.SearchAsync(searchTerm, pageNumber, pageSize, cancellationToken));

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateTenantRequest request, CancellationToken cancellationToken)
    {
        request.CreatedByUserId = Ams.Api.Security.AuthenticatedRequestContext.GetUserId(User);
        var id = await _service.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id }, new { id });
    }

    [HttpGet("{id:guid}/readiness")]
    public async Task<IActionResult> Readiness(Guid id, CancellationToken cancellationToken)
    {
        var readiness = await _service.GetReadinessAsync(id, cancellationToken);
        return readiness is null ? NotFound() : Ok(readiness);
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateTenantRequest request, CancellationToken cancellationToken)
    {
        request.ModifiedByUserId = Ams.Api.Security.AuthenticatedRequestContext.GetUserId(User);
        await _service.UpdateAsync(id, request, cancellationToken);
        return NoContent();
    }

    [HttpPatch("{id:guid}/suspend")]
    public async Task<IActionResult> Suspend(Guid id, CancellationToken cancellationToken)
    {
        await _service.SetStatusAsync(id, "Suspended", Ams.Api.Security.AuthenticatedRequestContext.GetUserId(User), cancellationToken);
        return NoContent();
    }

    [HttpPatch("{id:guid}/activate")]
    public async Task<IActionResult> Activate(Guid id, CancellationToken cancellationToken)
    {
        await _service.SetStatusAsync(id, "Active", Ams.Api.Security.AuthenticatedRequestContext.GetUserId(User), cancellationToken);
        return NoContent();
    }

    [HttpPatch("{id:guid}/terminate")]
    public async Task<IActionResult> Terminate(Guid id, CancellationToken cancellationToken)
    {
        await _service.SetStatusAsync(id, "Terminated", Ams.Api.Security.AuthenticatedRequestContext.GetUserId(User), cancellationToken);
        return NoContent();
    }
}
