using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Common.Dtos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class CampaignDispatchBoundaryTests
{
    private static CampaignDispatchController Controller(Guid tenant, bool actor, bool permission)
        => new(null!) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("tenant_id", tenant.ToString()) }.Concat(actor ? [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())] : []).Concat(permission ? [new Claim("permission", "MARKETING_MANAGE")] : []), "Test")) } } };

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Dispatch_RequiresActorAndManagePermission(bool actor, bool permission)
    {
        var tenant = Guid.NewGuid();
        Assert.IsType<ForbidResult>(await Controller(tenant, actor, permission).Dispatch(Guid.NewGuid(), tenant, default));
    }

    [Fact]
    public async Task Dispatch_RejectsForeignTenant()
        => Assert.IsType<ForbidResult>(await Controller(Guid.NewGuid(), true, true).Dispatch(Guid.NewGuid(), Guid.NewGuid(), default));

    [Fact]
    public async Task Approval_RejectsEmptyContact()
    {
        var tenant = Guid.NewGuid();
        Assert.IsType<BadRequestObjectResult>(await Controller(tenant, true, true).ApproveRecipient(Guid.NewGuid(), tenant, new(Guid.NewGuid(), Guid.Empty, null), default));
    }

    [Fact]
    public async Task CandidateRead_RejectsForeignTenant()
        => Assert.IsType<ForbidResult>(await Controller(Guid.NewGuid(), true, true).GetCandidates(Guid.NewGuid(), Guid.NewGuid(), true, null, default));

    [Fact]
    public async Task SegmentPreview_RejectsForeignTenant()
        => Assert.IsType<ForbidResult>(await Controller(Guid.NewGuid(), true, true).PreviewSegment(Guid.NewGuid(), Guid.NewGuid(), false, default));

    [Fact]
    public async Task SegmentApproval_RejectsEmptySelection()
    {
        var tenant = Guid.NewGuid();
        Assert.IsType<BadRequestObjectResult>(await Controller(tenant, true, true).ApproveSegment(Guid.NewGuid(), tenant, new([], false), default));
    }

    [Fact]
    public async Task Measurement_RequiresManagePermission()
    {
        var tenant = Guid.NewGuid();
        Assert.IsType<ForbidResult>(await Controller(tenant, true, false).GetMeasurement(Guid.NewGuid(), tenant, default));
    }

    [Fact]
    public async Task Attribution_RequiresEvidence()
    {
        var tenant = Guid.NewGuid();
        Assert.IsType<BadRequestObjectResult>(await Controller(tenant, true, true).AttributePolicy(Guid.NewGuid(), tenant, new(Guid.NewGuid(), Guid.NewGuid(), " "), default));
    }
}
