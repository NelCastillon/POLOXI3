using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Common.Dtos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class AnalyticsReportBoundaryTests
{
    [Fact]
    public async Task PreviewRejectsAnotherTenantBeforeOpeningDatabase()
    {
        var controller = CreateController(Guid.NewGuid(), "REPORT_VIEW");
        Assert.IsType<ForbidResult>(await controller.PreviewDefinition(Guid.NewGuid(), Guid.NewGuid(), default));
    }

    [Fact]
    public async Task ViewPermissionDoesNotGrantExport()
    {
        var tenantId = Guid.NewGuid();
        var controller = CreateController(tenantId, "REPORT_VIEW");
        Assert.IsType<ForbidResult>(await controller.DownloadDefinition(Guid.NewGuid(), tenantId, default));
    }

    [Fact]
    public void ScheduleDoesNotClaimDeliveryWithoutAWorker()
    {
        var tenantId = Guid.NewGuid();
        var controller = CreateController(tenantId, "REPORT_EXPORT");
        var result = Assert.IsType<ObjectResult>(controller.Schedule(new ScheduleReportRequest(tenantId, Guid.NewGuid(), "Daily", "Excel", "reports@example.com")));
        Assert.Equal(StatusCodes.Status501NotImplemented, result.StatusCode);
    }

    [Fact]
    public async Task DashboardDoesNotReadLegacyOperationalSnapshots()
    {
        var tenantId = Guid.NewGuid();
        var controller = new DashboardController(null!, null!)
        {
            ControllerContext = CreateController(tenantId, "REPORT_VIEW").ControllerContext
        };

        var result = Assert.IsType<OkObjectResult>(await controller.SearchRecords("SalesAnalytics", tenantId, null, default));
        var records = Assert.IsType<Ams.Application.Common.Models.PagedResult<DashboardController.DashboardRecordEnvelope>>(result.Value);
        Assert.Empty(records.Items);
        Assert.Equal(0, records.TotalCount);
    }

    [Fact]
    public async Task MarketingAnalyticsRejectsCrossTenantReadAndDoesNotFabricateRecalculation()
    {
        var controller = new MarketingPagesController(null!)
        {
            ControllerContext = CreateController(Guid.NewGuid(), "REPORT_VIEW").ControllerContext
        };

        Assert.IsType<ForbidResult>(await controller.SearchAnalytics(Guid.NewGuid(), null, null, default));
        var result = Assert.IsType<ObjectResult>(controller.RecalculateAnalyticsMetric(Guid.NewGuid()));
        Assert.Equal(StatusCodes.Status501NotImplemented, result.StatusCode);
    }

    [Fact]
    public async Task DashboardRejectsOtherTenantBeforeOpeningDatabase()
    {
        var controller = new DashboardController(null!, null!)
        {
            ControllerContext = CreateController(Guid.NewGuid(), "REPORT_VIEW").ControllerContext
        };

        Assert.IsType<ForbidResult>(await controller.SearchRecords("KpiDefinition", Guid.NewGuid(), null, default));
    }

    [Fact]
    public async Task InsightsRejectAnotherTenantBeforeOpeningDatabase()
    {
        var controller = CreateAiController(Guid.NewGuid());
        Assert.IsType<ForbidResult>(await controller.GetInsightCards(Guid.NewGuid(), null, default));
    }

    [Fact]
    public async Task DashboardReadPermissionDoesNotGrantDefinitionWrites()
    {
        var tenantId = Guid.NewGuid();
        var controller = new DashboardController(null!, null!)
        {
            ControllerContext = CreateController(tenantId, "DASHBOARD_VIEW").ControllerContext
        };
        var request = new UpsertDashboardRecordRequest(tenantId, "CustomDashboard", "Operations", "Operations", "Active", "{}");

        Assert.IsType<ForbidResult>(await controller.CreateRecord(request, default));
        Assert.IsType<ForbidResult>(await controller.UpdateRecord(Guid.NewGuid(), request, default));
    }

    [Fact]
    public void AssistantDoesNotReturnCannedAnalytics()
    {
        var tenantId = Guid.NewGuid();
        var controller = CreateAiController(tenantId);
        var result = Assert.IsType<ObjectResult>(controller.Ask(new AiAssistantAskRequest { TenantId = tenantId, Prompt = "What is my renewal risk?" }));
        Assert.Equal(StatusCodes.Status501NotImplemented, result.StatusCode);
    }

    private static AiInsightsController CreateAiController(Guid tenantId) => new(null!, null!)
    {
        ControllerContext = CreateController(tenantId, "REPORT_VIEW").ControllerContext
    };

    private static ReportsController CreateController(Guid tenantId, string permission) => new(null!, null!)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", tenantId.ToString()), new Claim("permission", permission)], "Test"))
            }
        }
    };
}
