using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class CsrWorkbenchAuthorizationTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ActorId = Guid.NewGuid();

    [Theory]
    [InlineData("CSR", true, false)]
    [InlineData("TENANT_ADMIN", true, true)]
    [InlineData("SYSTEM_ADMIN", true, true)]
    [InlineData("TENANT_ADMIN", false, true)]
    public async Task Get_PassesAuthenticatedIdentityAndPreservesSelectedScope(string role, bool teamScope, bool canViewAllTeams)
    {
        var service = new RecordingService();
        var controller = CreateController(service, role, ActorId);
        var branchId = Guid.NewGuid();
        var teamId = Guid.NewGuid();

        Assert.IsType<OkObjectResult>(await controller.Get(TenantId, teamScope, branchId, teamId));
        Assert.Equal((TenantId, ActorId, teamScope, canViewAllTeams, (Guid?)branchId, (Guid?)teamId), service.Request);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Get_RejectsDifferentTenantOrMissingActor(bool differentTenant)
    {
        var service = new RecordingService();
        var controller = CreateController(service, "SYSTEM_ADMIN", differentTenant ? ActorId : null);

        Assert.IsType<ForbidResult>(await controller.Get(differentTenant ? Guid.NewGuid() : TenantId, teamScope: true));
        Assert.Null(service.Request);
    }

    [Fact]
    public void Endpoint_RequiresAuthentication()
        => Assert.NotNull(Attribute.GetCustomAttribute(typeof(CsrWorkbenchController), typeof(AuthorizeAttribute)));

    private static CsrWorkbenchController CreateController(RecordingService service, string role, Guid? actorId)
    {
        var claims = new List<Claim> { new("tenant_id", TenantId.ToString()), new(ClaimTypes.Role, role), new("permission", "NAV_ALL") };
        if (actorId is Guid id) claims.Add(new(ClaimTypes.NameIdentifier, id.ToString()));
        return new CsrWorkbenchController(service)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) }
            }
        };
    }

    private sealed class RecordingService : ICsrWorkbenchService
    {
        public (Guid Tenant, Guid User, bool TeamScope, bool CanViewAllTeams, Guid? Branch, Guid? Team)? Request { get; private set; }

        public Task<CsrWorkbenchDto> GetWorkbenchAsync(Guid tenantId, Guid userId, bool teamScope, bool canViewAllTeams, Guid? branchId, Guid? teamId, CancellationToken cancellationToken)
        {
            Request = (tenantId, userId, teamScope, canViewAllTeams, branchId, teamId);
            return Task.FromResult(new CsrWorkbenchDto());
        }
    }
}
