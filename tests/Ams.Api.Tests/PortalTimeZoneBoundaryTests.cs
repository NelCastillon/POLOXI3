using System.Data;
using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class PortalTimeZoneBoundaryTests
{
    [Theory]
    [InlineData(false, "TENANT_ADMIN", false)]
    [InlineData(true, "USER", false)]
    [InlineData(true, "TENANT_ADMIN", true)]
    [InlineData(true, "SYSTEM_ADMIN", true)]
    public async Task Updates_RejectInvalidScopeBeforeDatabase(bool authenticated, string role, bool foreignTenant)
    {
        var tenant = Guid.NewGuid();
        var supplied = foreignTenant ? Guid.NewGuid() : tenant;
        var claims = new Claim[] { new("tenant_id", tenant.ToString()), new(ClaimTypes.Role, role) };
        var controller = new PortalAdminController(new RejectConnectionFactory())
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new(new ClaimsIdentity(claims, authenticated ? "Test" : null)) } }
        };
        Assert.IsType<ForbidResult>(await controller.UpdateMyAccount(supplied, new PortalMyAccountDto { TenantId = supplied }, CancellationToken.None));
        Assert.IsType<ForbidResult>(await controller.UpdateMyAccountProfile(new UpdatePortalMyAccountRequest { TenantId = supplied }, CancellationToken.None));
        if (foreignTenant || !authenticated)
            Assert.IsType<ForbidResult>(await controller.GetMyAccount(supplied, CancellationToken.None));
    }

    private sealed class RejectConnectionFactory : ISqlConnectionFactory
    {
        public Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Rejected callers must not access SQL.");
    }
}
