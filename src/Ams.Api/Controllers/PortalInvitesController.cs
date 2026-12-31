using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.PortalInvites;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize(Policy = "PortalAdministration")]
[Route("api/client/portal-invites")]
public sealed class PortalInvitesController : ControllerBase
{
    private readonly IPortalInviteService _service;

    public PortalInvitesController(IPortalInviteService service) => _service = service;

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreatePortalInviteRequest request, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.HasTenantAccess(User, request.TenantId)
            || AuthenticatedRequestContext.GetUserId(User) is not Guid actorId || actorId == Guid.Empty) return Forbid();
        request.CreatedByUserId = actorId;
        var id = await _service.CreateAsync(request, cancellationToken);
        return id == Guid.Empty ? BadRequest("Select an active contact on this account, use their current email address, and enter a future expiration.") : Ok(id);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || tenantId == Guid.Empty) return Forbid();
        var item = await _service.GetByIdAsync(tenantId, id, cancellationToken);
        return item is null ? NotFound() : Ok(item);
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
            ? Ok(await _service.SearchAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken)) : Forbid();
}
