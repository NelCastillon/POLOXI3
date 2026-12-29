using Ams.Api.Security;
using Ams.Application.Features.Iam;
using Ams.Application.Abstractions.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize(Roles = "SYSTEM_ADMIN,TENANT_ADMIN")]
[Route("api/user-management/{tenantId:guid}")]
public sealed class UserManagementController(IUserManagementWorkflowService service, IUserService users, IUserSessionService sessions) : ControllerBase
{
    [HttpGet("user-types")]
    public async Task<IActionResult> UserTypes(Guid tenantId, CancellationToken cancellationToken)
        => AuthenticatedRequestContext.HasTenantAccess(User, tenantId) ? Ok(await service.GetUserTypesAsync(tenantId, cancellationToken)) : Forbid();

    [HttpGet("teams")]
    public async Task<IActionResult> Teams(Guid tenantId, CancellationToken cancellationToken)
        => AuthenticatedRequestContext.HasTenantAccess(User, tenantId) ? Ok(await service.GetTeamsAsync(tenantId, cancellationToken)) : Forbid();

    [HttpGet("users/{userId:guid}/teams")]
    public async Task<IActionResult> Memberships(Guid tenantId, Guid userId, CancellationToken cancellationToken)
        => AuthenticatedRequestContext.HasTenantAccess(User, tenantId) ? Ok(await service.GetMembershipsAsync(tenantId, userId, cancellationToken)) : Forbid();

    [HttpPost("users/{userId:guid}/teams")]
    public async Task<IActionResult> Assign(Guid tenantId, Guid userId, AssignManagedUserTeamRequest request, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.HasTenantAccess(User, tenantId) || AuthenticatedRequestContext.GetUserId(User) is not Guid actorId) return Forbid();
        await service.AssignTeamAsync(tenantId, userId, request.TeamId, actorId, cancellationToken);
        return NoContent();
    }

    [HttpGet("invitations")]
    public async Task<IActionResult> Invitations(Guid tenantId, CancellationToken cancellationToken)
        => AuthenticatedRequestContext.HasTenantAccess(User, tenantId) ? Ok(await service.GetInvitationsAsync(tenantId, cancellationToken)) : Forbid();

    [HttpPost("users/{userId:guid}/mfa/reset")]
    public async Task<IActionResult> ResetMfa(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.HasTenantAccess(User, tenantId) || AuthenticatedRequestContext.GetUserId(User) is not Guid actorId) return Forbid();
        await service.ResetMfaAsync(tenantId, userId, actorId, cancellationToken);
        return NoContent();
    }

    [HttpPost("users/{userId:guid}/sessions/revoke")]
    public async Task<IActionResult> RevokeSessions(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.HasTenantAccess(User, tenantId)) return Forbid();
        var user = await users.GetByIdAsync(userId, cancellationToken);
        if (user is null || user.TenantId != tenantId) return NotFound();
        await sessions.RevokeAllAsync(tenantId, userId, "Revoked from User Management", cancellationToken);
        return NoContent();
    }

    [HttpPost("invitations")]
    public async Task<IActionResult> Invite(Guid tenantId, InviteManagedUserRequest request, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.HasTenantAccess(User, tenantId) || AuthenticatedRequestContext.GetUserId(User) is not Guid actorId) return Forbid();
        return Ok(new { id = await service.InviteAsync(tenantId, request, actorId, cancellationToken) });
    }

    [HttpPost("/api/user-management/invitations/accept")]
    [AllowAnonymous]
    [EnableRateLimiting("PublicOnboarding")]
    public async Task<IActionResult> Accept(AcceptManagedUserInvitationRequest request, CancellationToken cancellationToken)
    {
        await service.AcceptAsync(request, cancellationToken);
        return NoContent();
    }
}
