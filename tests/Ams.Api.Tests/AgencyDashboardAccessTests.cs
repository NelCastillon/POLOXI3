using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class AgencyDashboardAccessTests
{
    [Theory]
    [InlineData("TENANT_ADMIN")]
    [InlineData("SYSTEM_ADMIN")]
    public async Task EveryReportRejectsForeignTenant(string role)
    {
        var tenant = Guid.NewGuid();
        var service = new ReportService(tenant);
        var controller = Create(service, tenant, role);
        var foreign = Guid.NewGuid();
        Assert.IsType<ForbidResult>(await controller.GetOverview(foreign, default));
        Assert.IsType<ForbidResult>(await controller.GetKpis(foreign, default));
        Assert.IsType<ForbidResult>(await controller.GetBranchPerformance(foreign, default));
        Assert.IsType<ForbidResult>(await controller.GetProducerPerformance(foreign, default));
        Assert.IsType<ForbidResult>(await controller.GetRenewalPipeline(foreign, default));
        Assert.IsType<ForbidResult>(await controller.GetClaimsSummary(foreign, default));
        Assert.IsType<ForbidResult>(await controller.GetBillingSummary(foreign, default));
        Assert.Equal(0, service.Reads);
    }

    [Theory]
    [InlineData("NAV_ALL", false)]
    [InlineData("REPORT_VIEW", true)]
    [InlineData("DASHBOARD_VIEW", true)]
    public async Task ClaimsPermissionRequiresDashboardAccessAndCannotReadOtherReports(string dashboardPermission, bool allowed)
    {
        var tenant = Guid.NewGuid();
        var service = new ReportService(tenant);
        var controller = Create(service, tenant, "USER", "CLAIM_VIEW", dashboardPermission);
        var result = await controller.GetClaimsSummary(tenant, default);
        if (allowed) Assert.IsType<OkObjectResult>(result);
        else Assert.IsType<ForbidResult>(result);
        Assert.IsType<ForbidResult>(await controller.GetOverview(tenant, default));
        Assert.IsType<ForbidResult>(await controller.GetBillingSummary(tenant, default));
        Assert.Equal(allowed ? 1 : 0, service.Reads);
    }

    [Fact]
    public async Task MixedBillingReportRequiresBothModulePermissions()
    {
        var tenant = Guid.NewGuid();
        var service = new ReportService(tenant);
        Assert.IsType<ForbidResult>(await Create(service, tenant, "USER", "REPORT_VIEW", "BILLING_VIEW").GetBillingSummary(tenant, default));
        Assert.IsType<OkObjectResult>(await Create(service, tenant, "USER", "REPORT_VIEW", "BILLING_VIEW", "COMMISSION_VIEW").GetBillingSummary(tenant, default));
        Assert.Equal(1, service.Reads);
    }

    private static AgencyDashboardController Create(ReportService service, Guid tenant, string role, params string[] permissions)
    {
        Claim[] claims = [new("tenant_id", tenant.ToString()), new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new(ClaimTypes.Role, role), .. permissions.Select(p => new Claim("permission", p))];
        return new AgencyDashboardController(service)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new(new ClaimsIdentity(claims, "Test")) } }
        };
    }

    private sealed class ReportService(Guid tenant) : IAgencyDashboardService
    {
        public int Reads { get; private set; }
        private Task<T> Read<T>(Guid tenantId, T value)
        {
            Assert.Equal(tenant, tenantId);
            Reads++;
            return Task.FromResult(value);
        }
        public Task<AgencyExecutiveOverviewDto> GetExecutiveOverviewAsync(Guid tenantId, CancellationToken ct = default) => Read(tenantId, new AgencyExecutiveOverviewDto());
        public Task<AgencyKpiDto> GetKpisAsync(Guid tenantId, CancellationToken ct = default) => Read(tenantId, new AgencyKpiDto());
        public Task<List<BranchPerformanceDto>> GetBranchPerformanceAsync(Guid tenantId, CancellationToken ct = default) => Read(tenantId, new List<BranchPerformanceDto>());
        public Task<List<ProducerPerformanceDto>> GetProducerPerformanceAsync(Guid tenantId, CancellationToken ct = default) => Read(tenantId, new List<ProducerPerformanceDto>());
        public Task<RenewalPipelineDto> GetRenewalPipelineAsync(Guid tenantId, CancellationToken ct = default) => Read(tenantId, new RenewalPipelineDto());
        public Task<ClaimsSummaryDto> GetClaimsSummaryAsync(Guid tenantId, CancellationToken ct = default) => Read(tenantId, new ClaimsSummaryDto());
        public Task<BillingSummaryDto> GetBillingSummaryAsync(Guid tenantId, CancellationToken ct = default) => Read(tenantId, new BillingSummaryDto());
    }
}
