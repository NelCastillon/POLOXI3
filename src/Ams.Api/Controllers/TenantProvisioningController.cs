using Ams.Api.Security;
using Ams.Application.Features.Tenants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize(Policy = "PlatformAdmin")]
[Route("api/platform/tenants/{tenantId:guid}/provisioning")]
public sealed class TenantProvisioningController(ITenantProvisioningService service) : ControllerBase
{
    [HttpGet("invitations")]
    public async Task<IActionResult> Invitations(Guid tenantId, CancellationToken ct) => Ok(await service.GetInvitationsAsync(tenantId, ct));

    [HttpPost("invitations")]
    public async Task<IActionResult> Issue(Guid tenantId, CancellationToken ct)
    {
        var actor = AuthenticatedRequestContext.GetUserId(User);
        if (actor is null || actor == Guid.Empty) return Forbid();
        await service.IssueAsync(tenantId, actor.Value, ct);
        return Accepted(new { message = "Invitation queued. Acceptance does not activate agency login." });
    }

    [HttpPost("invitations/{invitationId:guid}/revoke")]
    public async Task<IActionResult> Revoke(Guid tenantId, Guid invitationId, CancellationToken ct)
    {
        var actor = AuthenticatedRequestContext.GetUserId(User);
        if (actor is null || actor == Guid.Empty) return Forbid();
        await service.RevokeAsync(tenantId, invitationId, actor.Value, ct);
        return NoContent();
    }

    [HttpPost("setup")]
    public async Task<IActionResult> Setup(Guid tenantId, TenantProvisioningSetupRequest request, CancellationToken ct)
    {
        var actor = AuthenticatedRequestContext.GetUserId(User);
        if (actor is null || actor == Guid.Empty) return Forbid();
        await service.SetupAsync(tenantId, request, actor.Value, ct);
        return Ok(new { message = "Agency setup completed. Manual activation remains required." });
    }

    [HttpPost("/api/tenant-onboarding/invitations/accept")]
    [AllowAnonymous]
    [EnableRateLimiting("PublicOnboarding")]
    public async Task<IActionResult> Accept(AcceptTenantAdministratorInvitationRequest request, CancellationToken ct)
    {
        await service.AcceptAsync(request, ct);
        return Ok(new { message = "Administrator account created. Your agency remains unavailable for login until a platform administrator activates it." });
    }
}
