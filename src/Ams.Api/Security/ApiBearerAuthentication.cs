using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace Ams.Api.Security;

public sealed class ApiAccessTokenService(IDataProtectionProvider protection, TimeProvider clock)
{
    public const string Scheme = "AmsBearer";
    private readonly ITimeLimitedDataProtector _protector = protection.CreateProtector("AMS.Api.AccessToken.v2").ToTimeLimitedDataProtector();
    public string Issue(AuthenticatedUserDto user, Guid sessionId, out DateTimeOffset expires)
    {
        expires = clock.GetUtcNow().AddMinutes(30);
        return _protector.Protect(JsonSerializer.Serialize(new Identity(user.UserId, user.TenantId, user.UserName, sessionId)), expires);
    }
    public Identity Read(string token) => JsonSerializer.Deserialize<Identity>(_protector.Unprotect(token, out _))
        ?? throw new InvalidOperationException("Invalid access token.");
    public sealed record Identity(Guid UserId, Guid TenantId, string UserName, Guid SessionId);
}

public sealed class ApiBearerAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    ApiAccessTokenService tokens, IAuthRepository auth, ITenantRepository tenants, IUserSessionRepository sessions)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var authorization = Request.Headers.Authorization.ToString();
        if (string.IsNullOrEmpty(authorization) && Request.Path.StartsWithSegments("/hubs/lead-scoring") && Request.Query.TryGetValue("access_token", out var queryToken))
            authorization = "Bearer " + queryToken.ToString();
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();
        ApiAccessTokenService.Identity identity;
        try { identity = tokens.Read(authorization[7..].Trim()); }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or JsonException or InvalidOperationException or FormatException)
        { return AuthenticateResult.Fail("Invalid or expired access token."); }
        if (identity.UserId == Guid.Empty || identity.TenantId == Guid.Empty || identity.SessionId == Guid.Empty) return AuthenticateResult.Fail("Invalid identity.");
        if (!await sessions.IsActiveApiSessionAsync(identity.SessionId, identity.TenantId, identity.UserId, Context.RequestAborted))
            return AuthenticateResult.Fail("Session is unavailable.");
        var tenant = await tenants.GetByIdAsync(identity.TenantId, Context.RequestAborted);
        if (tenant is null || !tenant.IsActive || !string.Equals(tenant.StatusCode, "Active", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.Fail("Organization is unavailable.");
        var user = await auth.GetLoginCredentialAsync(identity.TenantId, identity.UserName, Context.RequestAborted);
        if (user is null || user.UserId != identity.UserId || user.TenantId != identity.TenantId || user.IsLockedOut || !string.Equals(user.StatusCode, "Active", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.Fail("User is unavailable.");
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.UserId.ToString()), new("sub", user.UserId.ToString()),
            new("tenant_id", user.TenantId.ToString()), new(ClaimTypes.Name, user.DisplayName ?? user.FullName), new(ClaimTypes.Email, user.Email)
        };
        foreach (var role in (user.AssignedRoleCodes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) claims.Add(new(ClaimTypes.Role, role));
        foreach (var permission in (user.EffectivePermissionCodes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) claims.Add(new("permission", permission));
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, ApiAccessTokenService.Scheme)), ApiAccessTokenService.Scheme));
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        if (Request.Path.StartsWithSegments("/api/intelligence/quick-search"))
        {
            var user = Context.User;
            var correlationId = Guid.TryParseExact(Request.Headers["X-Correlation-ID"].ToString(), "N", out var id)
                ? id.ToString("N")
                : Context.TraceIdentifier;
            Logger.LogWarning("Quick Search authorization denied. Authenticated: {IsAuthenticated}. Has administrator role: {IsAdministrator}. Has search permission or NAV_ALL: {HasPermission}. Correlation ID: {CorrelationId}",
                user.Identity?.IsAuthenticated == true,
                AuthenticatedRequestContext.HasIntelligenceAdministratorRole(user),
                IntelligencePermissionAuthorizationHandler.HasPermission(user, IntelligencePolicies.Search),
                correlationId);
        }

        return base.HandleForbiddenAsync(properties);
    }
}
