using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Abstractions.Persistence;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class AuthController : ControllerBase
{
    private readonly IAuthService _service;

    private readonly ITenantService _tenants;
    private readonly IAuthRepository _users;
    private readonly IRoleRepository _roles;
    private readonly ApiAccessTokenService _tokens;
    private readonly IUserSessionRepository _sessions;
    public AuthController(IAuthService service, ITenantService tenants, IAuthRepository users, IRoleRepository roles, ApiAccessTokenService tokens, IUserSessionRepository sessions)
    {
        _service = service;
        _tenants=tenants; _users=users; _roles=roles; _tokens=tokens;
        _sessions = sessions;
    }

    [AllowAnonymous]
    [HttpPost("organization")]
    public async Task<IActionResult> Organization([FromBody] OrganizationLookupRequest request, CancellationToken cancellationToken)
    {
        var matches=(await _tenants.SearchAsync(request.Organization.Trim(),1,100,cancellationToken)).Items
            .Where(t=>t.IsActive && t.StatusCode=="Active" &&
                (string.Equals(t.TenantCode,request.Organization.Trim(),StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(t.TenantName,request.Organization.Trim(),StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(t.PrimaryDomain,request.Organization.Trim(),StringComparison.OrdinalIgnoreCase))).ToArray();
        return matches.Length==1 ? Ok(new { matches[0].TenantId, matches[0].TenantCode, matches[0].TenantName }) : NotFound();
    }

    [AllowAnonymous]
    [HttpPost("validate")]
    public async Task<IActionResult> Validate([FromBody] ValidateLoginRequest request, CancellationToken cancellationToken)
    {
        var tenant=await _tenants.GetByIdAsync(request.TenantId,cancellationToken);
        if(tenant is null || !tenant.IsActive || tenant.StatusCode!="Active") return Unauthorized();
        var result = await _service.ValidateCredentialsAsync(
            request.TenantId,
            request.UserNameOrEmail,
            request.Password,
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            Request.Headers.UserAgent.ToString(),
            cancellationToken);

        if(result?.User is { } user) await IssueAsync(user,cancellationToken);
        return result is null ? Unauthorized() : Ok(result);
    }

    [AllowAnonymous]
    [HttpPost("2fa/verify")]
    public async Task<IActionResult> VerifyTwoFactor([FromBody] VerifyTwoFactorRequest request, CancellationToken cancellationToken)
    {
        var tenant=await _tenants.GetByIdAsync(request.TenantId,cancellationToken);
        if(tenant is null || !tenant.IsActive || tenant.StatusCode!="Active") return Unauthorized();
        var user = await _service.VerifyTwoFactorAsync(
            request,
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            Request.Headers.UserAgent.ToString(),
            cancellationToken);

        if(user is not null) await IssueAsync(user,cancellationToken);
        return user is null ? Unauthorized() : Ok(user);
    }

    [Authorize]
    [HttpPost("register")]
    public async Task<IActionResult> Register([FromBody] RegisterLoginUserRequest request, CancellationToken cancellationToken)
    {
        if(!AuthenticatedRequestContext.CanManageUsers(User,request.TenantId)) return Forbid();
        var role=await _roles.GetByIdAsync(request.RoleId,cancellationToken);
        if(role is null || !role.IsActive || (role.TenantId!=Guid.Empty && role.TenantId!=request.TenantId) || RolesController.IsReserved(role.RoleCode)) return Forbid();
        request.CreatedByUserId=AuthenticatedRequestContext.GetUserId(User);
        var id = await _service.RegisterLoginUserAsync(request, cancellationToken);
        return Created($"api/users/{id}", new { id });
    }

    private async Task IssueAsync(AuthenticatedUserDto user,CancellationToken ct)
    {
        var tenant=await _tenants.GetByIdAsync(user.TenantId,ct);
        var current=await _users.GetLoginCredentialAsync(user.TenantId,user.UserName,ct);
        if(tenant is null || !tenant.IsActive || tenant.StatusCode!="Active" || current is null || current.UserId!=user.UserId || current.IsLockedOut || current.StatusCode!="Active")
            throw new UnauthorizedAccessException("User or organization is unavailable.");
        user.TenantCode=tenant.TenantCode; user.TenantName=tenant.TenantName;
        user.RoleCodes=(current.AssignedRoleCodes??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        user.PermissionCodes=(current.EffectivePermissionCodes??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        var sessionId = Guid.NewGuid();
        var token = _tokens.Issue(user, sessionId, out var expires);
        await _sessions.CreateApiSessionAsync(sessionId, user.TenantId, user.UserId, expires.UtcDateTime,
            HttpContext.Connection.RemoteIpAddress?.ToString(), Request.Headers.UserAgent.ToString(), ct);
        user.AccessToken = token;
        user.AccessTokenExpiresUtc = expires;
    }
}

public sealed class OrganizationLookupRequest
{
    [Required,StringLength(253,MinimumLength=2)] public string Organization { get; set; }=string.Empty;
}

public sealed class ValidateLoginRequest
{
    public Guid TenantId { get; set; }
    [Required,StringLength(320)] public string UserNameOrEmail { get; set; } = string.Empty;
    [Required,StringLength(128)] public string Password { get; set; } = string.Empty;
}
