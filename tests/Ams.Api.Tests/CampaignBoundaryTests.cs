using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Common.Dtos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class CampaignBoundaryTests
{
    private readonly Guid _tenantId = Guid.NewGuid();

    private CommunicationPagesController Controller()
    {
        return new CommunicationPagesController(null!)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", _tenantId.ToString())], "Test"))
                }
            }
        };
    }

    [Fact]
    public async Task ForeignTenantRead_IsRejectedBeforeDatabaseAccess()
        => Assert.IsType<ForbidResult>(await Controller().GetCampaigns(Guid.NewGuid(), null));

    [Fact]
    public async Task ForeignTenantWrite_IsRejectedBeforeDatabaseAccess()
        => Assert.IsType<ForbidResult>(await Controller().CreateCampaign(new CommunicationCampaignDto { TenantId = Guid.NewGuid() }, default));

    [Theory]
    [InlineData("Active")]
    [InlineData("Completed")]
    public async Task UnsupportedDeliveryState_IsRejectedBeforeDatabaseAccess(string status)
        => Assert.IsType<ConflictObjectResult>(await Controller().CreateCampaign(new CommunicationCampaignDto { TenantId = _tenantId, Name = "Test", Segment = "Test audience", Status = status }, default));

    [Fact]
    public async Task CampaignSeed_IsRetiredWithoutDatabaseAccess()
    {
        var result = Assert.IsType<ObjectResult>(await Controller().EnsureCampaignSeed(_tenantId, default));
        Assert.Equal(410, result.StatusCode);
    }

    [Fact]
    public async Task ScheduledCampaign_RequiresExplicitDate()
        => Assert.IsType<BadRequestObjectResult>(await Controller().CreateCampaign(new CommunicationCampaignDto { TenantId = _tenantId, Name = "Test", Segment = "Test audience", Status = "Scheduled" }, default));

    [Fact]
    public async Task ForeignTenantReadiness_IsRejectedBeforeDatabaseAccess()
        => Assert.IsType<ForbidResult>(await Controller().GetCampaignReadiness(Guid.NewGuid(), Guid.NewGuid(), default));

    [Fact]
    public void Readiness_WithUnresolvedAudience_CannotDispatch()
        => Assert.False(new CommunicationCampaignReadinessDto { Blockers = ["Verified membership required"] }.CanDispatch);

    private MarketingPagesController MarketingController()
        => new(null!) { ControllerContext = Controller().ControllerContext };

    [Fact]
    public async Task EmailBlastSend_DoesNotFabricateDelivery()
        => Assert.IsType<ConflictObjectResult>(await MarketingController().SendEmailBlast(Guid.NewGuid(), default));

    [Fact]
    public async Task ForeignTenantEmailBlastWrite_IsRejectedBeforeDatabaseAccess()
        => Assert.IsType<ForbidResult>(await MarketingController().CreateEmailBlast(new MarketingEmailBlastDto { TenantId = Guid.NewGuid() }, default));

    [Theory]
    [InlineData("Sent")]
    [InlineData("Active")]
    [InlineData("Completed")]
    public async Task EmailBlastDeliveryState_CannotBeForged(string status)
        => Assert.IsType<ConflictObjectResult>(await MarketingController().CreateEmailBlast(new MarketingEmailBlastDto { TenantId = _tenantId, Status = status }, default));
}
