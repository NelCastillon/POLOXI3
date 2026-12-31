using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Features.RenewalRetention;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class RenewalRetentionBoundaryTests
{
    [Fact]
    public async Task RequestedTenantMustMatchAuthenticatedTenant()
    {
        var controller = Create(Guid.NewGuid());
        var otherTenant = Guid.NewGuid();
        Assert.IsType<ForbidResult>(await controller.GetCenter(otherTenant, default));
        Assert.IsType<ForbidResult>(await controller.CreateCase(new() { TenantId = otherTenant }, default));
        Assert.IsType<ForbidResult>(await controller.LaunchPlacement(Guid.NewGuid(), new LaunchRenewalPlacementRequest(otherTenant, null), default));
    }

    [Fact]
    public async Task RecordEndpointsRequireAuthenticatedTenantContext()
    {
        var controller = Create(null);
        var id = Guid.NewGuid();
        Assert.IsType<ForbidResult>(await controller.GetDetail(id, default));
        Assert.IsType<ForbidResult>(await controller.UpdateStage(id, new(), default));
        Assert.IsType<ForbidResult>(await controller.AddActivity(new(), default));
        Assert.IsType<ForbidResult>(await controller.AddOffer(new(), default));
        Assert.IsType<ForbidResult>(await controller.UpdateOfferStatus(id, new(), default));
    }

    private static RenewalRetentionController Create(Guid? tenant) => new(null!)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(tenant is Guid id ? [new Claim("tenant_id", id.ToString())] : [], "Test"))
            }
        }
    };
}
