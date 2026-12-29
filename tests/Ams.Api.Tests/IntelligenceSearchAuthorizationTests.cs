using System.Security.Claims;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace Ams.Api.Tests;

public sealed class IntelligenceSearchAuthorizationTests
{
    [Theory]
    [InlineData("TENANT_ADMIN")]
    [InlineData("tenant_admin")]
    [InlineData("Tenant_Admin")]
    public async Task TenantAdministrator_CanSearchWithTheSamePermissionScope(string role)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "Test"));

        Assert.True(await CanSearchAsync(user));
        Assert.Contains("NAV_ALL", AuthenticatedRequestContext.GetGrantedPermissions(user));
    }

    [Fact]
    public async Task ExplicitSearchPermission_IsCaseInsensitive()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("permission", "INTELLIGENCE.SEARCH")], "Test"));

        Assert.True(await CanSearchAsync(user));
        Assert.DoesNotContain("NAV_ALL", AuthenticatedRequestContext.GetGrantedPermissions(user));
    }

    [Theory]
    [InlineData("CSR", "Test")]
    [InlineData("ADMINISTRATOR", "Test")]
    [InlineData("TENANT_ADMIN", null)]
    public async Task UnprivilegedOrUnauthenticatedUsers_CannotSearch(string role, string? authenticationType)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], authenticationType));

        Assert.False(await CanSearchAsync(user));
        Assert.DoesNotContain("NAV_ALL", AuthenticatedRequestContext.GetGrantedPermissions(user));
    }

    private static async Task<bool> CanSearchAsync(ClaimsPrincipal user)
    {
        var context = new AuthorizationHandlerContext([new IntelligencePermissionRequirement(IntelligencePolicies.Search)], user, null);
        await new IntelligencePermissionAuthorizationHandler().HandleAsync(context);
        return context.HasSucceeded;
    }
}
