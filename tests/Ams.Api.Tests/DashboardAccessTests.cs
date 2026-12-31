using System.Data;
using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class DashboardAccessTests
{
    [Theory]
    [InlineData("TENANT_ADMIN")]
    [InlineData("SYSTEM_ADMIN")]
    public async Task CrossTenantRequestsAreRejected(string role)
    {
        var tenant = Guid.NewGuid();
        var service = new DashboardServiceStub();
        var controller = CreateController(service, tenant, role);
        Assert.IsType<ForbidResult>(await controller.GetKpi(Guid.NewGuid()));
        Assert.Null(service.RequestedTenant);
    }

    [Fact]
    public async Task NavigationPermissionDoesNotGrantDashboardAccess()
    {
        var tenant = Guid.NewGuid();
        var service = new DashboardServiceStub();
        var controller = CreateController(service, tenant, "USER", "NAV_ALL");
        Assert.IsType<ForbidResult>(await controller.GetKpi(tenant));
        Assert.Null(service.RequestedTenant);
    }

    [Fact]
    public async Task CrmViewerGetsZeroForVisibleCountsAndNoRestrictedMetrics()
    {
        var tenant = Guid.NewGuid();
        var service = new DashboardServiceStub();
        var controller = CreateController(service, tenant, "USER", "DASHBOARD_VIEW", "CRM_VIEW");
        var snapshot = Assert.IsType<DashboardKpiDto>(Assert.IsType<OkObjectResult>(await controller.GetKpi(tenant)).Value);
        Assert.Equal(tenant, service.RequestedTenant);
        Assert.Equal(0, snapshot.OpenLeads);
        Assert.Equal(2, snapshot.OpenOpportunities);
        Assert.Null(snapshot.TotalTenants);
        Assert.Null(snapshot.TotalUsers);
        Assert.Null(snapshot.ActiveAccounts);
        Assert.Null(snapshot.PendingApprovals);
        Assert.Null(snapshot.CollectedThisMonthAmount);
        Assert.Null(snapshot.PendingCommissionsAmount);
        Assert.False(snapshot.CanViewPlatform);
    }

    [Fact]
    public async Task TenantAdminGetsTenantMetricsButNotPlatformAccess()
    {
        var tenant = Guid.NewGuid();
        var controller = CreateController(new DashboardServiceStub(), tenant, "TENANT_ADMIN");
        var snapshot = Assert.IsType<DashboardKpiDto>(Assert.IsType<OkObjectResult>(await controller.GetKpi(tenant)).Value);
        Assert.Equal(12, snapshot.TotalUsers);
        Assert.Equal(100m, snapshot.CollectedThisMonthAmount);
        Assert.Equal(4, snapshot.PendingApprovals);
        Assert.Null(snapshot.TotalTenants);
        Assert.False(snapshot.CanViewPlatform);
    }

    [Fact]
    public async Task SavedViewsRejectCrossTenantReadsAndWrites()
    {
        var controller = CreateController(new DashboardServiceStub(), Guid.NewGuid(), "TENANT_ADMIN");
        var otherTenant = Guid.NewGuid();
        var request = new SaveDashboardViewRequest("My view", "all", "default", "overview", null);

        Assert.IsType<ForbidResult>(await controller.GetSavedViews("executive", otherTenant, default));
        Assert.IsType<ForbidResult>(await controller.SaveView("executive", otherTenant, request, default));
    }

    [Theory]
    [InlineData("executive", "NAV_ALL")]
    [InlineData("branch-performance", "DASHBOARD_VIEW")]
    public async Task SavedViewsUseTheDashboardAccessBoundary(string dashboardCode, string permission)
    {
        var tenant = Guid.NewGuid();
        var controller = CreateController(new DashboardServiceStub(), tenant, "USER", permission);
        var request = new SaveDashboardViewRequest("My view", "all", "default", "overview", null);

        Assert.IsType<ForbidResult>(await controller.GetSavedViews(dashboardCode, tenant, default));
        Assert.IsType<ForbidResult>(await controller.SaveView(dashboardCode, tenant, request, default));
    }

    [Fact]
    public async Task SavedViewsRejectInvalidFilterBeforeOpeningDatabase()
    {
        var tenant = Guid.NewGuid();
        var controller = CreateController(new DashboardServiceStub(), tenant, "USER", "DASHBOARD_VIEW");
        var request = new SaveDashboardViewRequest("My view", "claims", "default", "overview", null);

        Assert.IsType<BadRequestObjectResult>(await controller.SaveView("executive", tenant, request, default));
    }

    private static DashboardController CreateController(DashboardServiceStub service, Guid tenant, string role, params string[] permissions)
    {
        Claim[] claims = [new("tenant_id", tenant.ToString()), new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new(ClaimTypes.Role, role), .. permissions.Select(p => new Claim("permission", p))];
        return new DashboardController(service, new RejectConnectionFactory())
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new(new ClaimsIdentity(claims, "Test")) } }
        };
    }

    private sealed class DashboardServiceStub : IDashboardService
    {
        public Guid? RequestedTenant { get; private set; }

        public Task<DashboardKpiDto> GetKpiAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            RequestedTenant = tenantId;
            return Task.FromResult(new DashboardKpiDto
            {
                TotalTenants = 1, TotalUsers = 12, OpenLeads = 0, OpenOpportunities = 2,
                ActiveAccounts = 6, PendingApprovals = 4, CollectedThisMonthAmount = 100m, PendingCommissionsAmount = 20m
            });
        }
    }

    private sealed class RejectConnectionFactory : ISqlConnectionFactory
    {
        public Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("The root dashboard must not initialize sample data.");
    }
}
