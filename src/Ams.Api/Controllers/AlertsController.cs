using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Alerts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/alerts")]
public sealed class AlertsController : ControllerBase
{
    private readonly IAlertService _service;

    public AlertsController(IAlertService service) => _service = service;

    [HttpGet]
    public async Task<IActionResult> Search(
        [FromQuery] string? searchTerm   = null,
        [FromQuery] string? statusCode   = null,
        [FromQuery] string? severityCode = null,
        [FromQuery] string? regionCode   = null,
        [FromQuery] Guid?   tenantId     = null,
        [FromQuery] bool?   openOnly     = null,
        [FromQuery] int     pageNumber   = 1,
        [FromQuery] int     pageSize     = 25,
        CancellationToken cancellationToken = default)
    {
        if (AuthorizeAlertAccess(out var scope, out _) is { } denied) return denied;
        if (tenantId.HasValue && !AuthenticatedRequestContext.HasTenantAccess(User, tenantId.Value)) return Forbid();
        var result = await _service.SearchAsync(searchTerm, statusCode, severityCode, regionCode, tenantId ?? scope, openOnly, pageNumber, pageSize, cancellationToken);
        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken = default)
    {
        if (AuthorizeAlertAccess(out var scope, out _) is { } denied) return denied;
        var alert = await _service.GetByIdAsync(id, cancellationToken);
        return alert is null || (scope.HasValue && alert.TenantId != scope) ? NotFound() : Ok(alert);
    }

    [HttpGet("open-count")]
    public async Task<IActionResult> GetOpenCount(CancellationToken cancellationToken = default)
    {
        if (AuthorizeAlertAccess(out var scope, out _) is { } denied) return denied;
        var count = scope.HasValue
            ? (await _service.SearchAsync(null, null, null, tenantId: scope, openOnly: true, pageSize: 1, cancellationToken: cancellationToken)).TotalCount
            : await _service.GetOpenCountAsync(cancellationToken);
        return Ok(new { Count = count });
    }

    [HttpPatch("{id:guid}/acknowledge")]
    public async Task<IActionResult> Acknowledge(Guid id, [FromBody] AcknowledgeAlertRequest request, CancellationToken cancellationToken = default)
    {
        return await MutateAsync(id, request, (actor, ct) =>
        {
            request.AcknowledgedByUserId = actor;
            return _service.AcknowledgeAsync(id, request, ct);
        }, cancellationToken);
    }

    [HttpPatch("{id:guid}/resolve")]
    public async Task<IActionResult> Resolve(Guid id, [FromBody] ResolveAlertRequest request, CancellationToken cancellationToken = default)
    {
        return await MutateAsync(id, request, (actor, ct) =>
        {
            request.ResolvedByUserId = actor;
            return _service.ResolveAsync(id, request, ct);
        }, cancellationToken);
    }

    [HttpPatch("{id:guid}/assign")]
    public async Task<IActionResult> Assign(Guid id, [FromBody] AssignAlertRequest request, CancellationToken cancellationToken = default)
    {
        return await MutateAsync(id, request, (_, ct) => _service.AssignAsync(id, request, ct), cancellationToken);
    }

    [HttpPatch("{id:guid}/escalate")]
    public async Task<IActionResult> Escalate(Guid id, [FromBody] EscalateAlertRequest request, CancellationToken cancellationToken = default)
    {
        return await MutateAsync(id, request, (_, ct) => _service.EscalateAsync(id, request, ct), cancellationToken);
    }

    private async Task<IActionResult> MutateAsync(Guid id, AlertMutationRequest request, Func<Guid, CancellationToken, Task<bool>> mutate, CancellationToken ct)
    {
        if (AuthorizeAlertAccess(out _, out var actor) is { } denied) return denied;
        var tenant = AuthenticatedRequestContext.GetTenantId(User);
        var alert = await _service.GetByIdAsync(id, ct);
        if (alert is null || (alert.TenantId != tenant && !(alert.TenantId is null && User.IsInRole("SYSTEM_ADMIN")))) return NotFound();
        request.TenantScope = tenant;
        request.PlatformAlert = alert.TenantId is null;
        return await mutate(actor, ct) ? NoContent() : Conflict(new ProblemDetails
        {
            Title = "Alert action was not applied.",
            Detail = "Refresh the alert to check its current state. If assigning it, make sure the owner is active in your tenant."
        });
    }

    private IActionResult? AuthorizeAlertAccess(out Guid? scope, out Guid actor)
    {
        scope = AuthenticatedRequestContext.GetTenantId(User);
        actor = AuthenticatedRequestContext.GetUserId(User) ?? Guid.Empty;
        if (User.Identity?.IsAuthenticated != true || actor == Guid.Empty || scope is null || scope == Guid.Empty) return Unauthorized();
        if (User.IsInRole("SYSTEM_ADMIN")) scope = null;
        else if (!AuthenticatedRequestContext.HasIntelligenceAdministratorRole(User)) return Forbid();
        return null;
    }
}
