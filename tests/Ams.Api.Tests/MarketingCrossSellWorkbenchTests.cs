using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Common.Dtos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class MarketingCrossSellWorkbenchTests
{
    [Fact]
    public async Task CrossSellReadsAndUpdatesRejectOtherTenantBeforeAccessingDatabase()
    {
        var controller = CreateController(Guid.NewGuid());
        var otherTenant = Guid.NewGuid();
        var id = Guid.NewGuid();

        Assert.IsType<ForbidResult>(await controller.SearchCrossSell(otherTenant, default));
        Assert.IsType<ForbidResult>(await controller.GetCrossSell(id, otherTenant, default));
        Assert.IsType<ForbidResult>(await controller.UpdateCrossSell(id, new MarketingCrossSellOpportunityDto { TenantId = otherTenant }, default));
    }

    [Fact]
    public void UnconfiguredProducerGoalDoesNotReportZeroPercentAttainment()
    {
        var goal = new WorkbenchGoalDto { WrittenPremium = 200 };
        Assert.Null(goal.WrittenPct);
        Assert.Null(goal.RetentionRate);

        goal.GoalPremium = 400;
        Assert.Equal(50d, goal.WrittenPct);
    }

    private static MarketingPagesController CreateController(Guid tenantId) => new(null!)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", tenantId.ToString())], "Test"))
            }
        }
    };
}
