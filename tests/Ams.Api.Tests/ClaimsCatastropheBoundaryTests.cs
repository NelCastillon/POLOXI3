using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Features.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class ClaimsCatastropheBoundaryTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task ContactUpdate_RejectsDifferentTenantBeforeCallingService()
    {
        var result = await Controller().MarkAffectedInsuredContacted(Guid.NewGuid(), Guid.NewGuid(), default);
        Assert.IsType<ForbidResult>(result);
    }

    [Fact]
    public async Task GeoTag_RejectsDifferentTenantBeforeCallingService()
    {
        var result = await Controller().ApplyGeoTag(Guid.NewGuid(), Guid.NewGuid(), new(), default);
        Assert.IsType<ForbidResult>(result);
    }

    [Theory]
    [InlineData("TX", 0)]
    [InlineData(null, -1)]
    public async Task GeoTag_RejectsUnsupportedOrInvalidFilters(string? states, int minimum)
    {
        var result = await Controller().ApplyGeoTag(Guid.NewGuid(), TenantId, new() { States = states, MinTiv = minimum }, default);
        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public void Blast_DoesNotCallServiceOrReportDelivery()
    {
        var result = Assert.IsType<ObjectResult>(Controller().SendCatBlast(Guid.NewGuid(), new CatBlastRequest { TenantId = TenantId }));
        Assert.Equal(StatusCodes.Status501NotImplemented, result.StatusCode);
        Assert.Contains("No messages were sent", Assert.IsType<ProblemDetails>(result.Value).Detail);
    }

    private static ClaimsController Controller() => new(null!)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", TenantId.ToString())], "Test"))
            }
        }
    };
}
