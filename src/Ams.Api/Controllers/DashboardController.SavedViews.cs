using Ams.Api.Security;
using Ams.Application.Common;
using Ams.Application.Common.Dtos;
using Dapper;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

public sealed partial class DashboardController
{
    [HttpGet("saved-views/{dashboardCode}")]
    public async Task<IActionResult> GetSavedViews(string dashboardCode, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        if (!CanAccessSavedViews(dashboardCode, tenantId, out var userId)) return Forbid();
        const string sql = """
            SELECT ViewName, FilterCode, SortCode, LayoutCode, SearchTerm
            FROM Analytics.DashboardSavedView
            WHERE TenantId = @TenantId AND UserId = @UserId AND DashboardCode = @DashboardCode AND IsDeleted = 0
            ORDER BY ViewName;
            """;
        using var connection = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return Ok((await connection.QueryAsync<DashboardSavedViewDto>(new CommandDefinition(sql,
            new { TenantId = tenantId, UserId = userId, DashboardCode = dashboardCode }, cancellationToken: cancellationToken))).AsList());
    }

    [HttpPut("saved-views/{dashboardCode}")]
    public async Task<IActionResult> SaveView(string dashboardCode, [FromQuery] Guid tenantId, [FromBody] SaveDashboardViewRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccessSavedViews(dashboardCode, tenantId, out var userId)) return Forbid();
        if (string.IsNullOrWhiteSpace(request.ViewName) || !ValidViewCodes(dashboardCode, request)) return BadRequest("Invalid dashboard view settings.");
        const string sql = """
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            UPDATE Analytics.DashboardSavedView WITH (UPDLOCK, SERIALIZABLE)
            SET FilterCode = @FilterCode, SortCode = @SortCode, LayoutCode = @LayoutCode, SearchTerm = @SearchTerm,
                ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @UserId, IsDeleted = 0
            WHERE TenantId = @TenantId AND UserId = @UserId AND DashboardCode = @DashboardCode AND ViewName = @ViewName;
            IF @@ROWCOUNT = 0
                INSERT INTO Analytics.DashboardSavedView (TenantId, UserId, DashboardCode, ViewName, FilterCode, SortCode, LayoutCode, SearchTerm, CreatedByUserId)
                VALUES (@TenantId, @UserId, @DashboardCode, @ViewName, @FilterCode, @SortCode, @LayoutCode, @SearchTerm, @UserId);
            COMMIT;
            """;
        using var connection = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(sql, new { TenantId = tenantId, UserId = userId, DashboardCode = dashboardCode,
            ViewName = request.ViewName.Trim(), request.FilterCode, request.SortCode, request.LayoutCode, SearchTerm = request.SearchTerm?.Trim() ?? string.Empty }, cancellationToken: cancellationToken));
        return NoContent();
    }

    private bool CanAccessSavedViews(string dashboardCode, Guid tenantId, out Guid userId)
    {
        userId = AuthenticatedRequestContext.GetUserId(User) ?? Guid.Empty;
        return userId != Guid.Empty && User.Identity?.IsAuthenticated == true
            && AuthenticatedRequestContext.HasTenantAccess(User, tenantId) && (dashboardCode switch
        {
            "executive" => AuthenticatedRequestContext.HasIntelligenceAdministratorRole(User)
                || AuthenticatedRequestContext.GetGrantedPermissions(User).Intersect(["DASHBOARD_VIEW", "REPORT_VIEW"], StringComparer.OrdinalIgnoreCase).Any(),
            "branch-performance" => AgencyDashboardAccess.Allows(User, AgencyDashboardAccess.Admin),
            _ => false
        });
    }

    private static bool ValidViewCodes(string dashboardCode, SaveDashboardViewRequest request) => dashboardCode switch
    {
        "executive" => request.FilterCode is "all" or "pipeline" or "operations" && request.SortCode == "default" && request.LayoutCode == "overview",
        "branch-performance" => request.FilterCode is "all" or "premium" or "policies" or "retention" or "claims" or "ar"
            && request.SortCode is "premium" or "retention" or "policies" or "ar" or "claims"
            && request.LayoutCode is "overview" or "performance" or "risk" or "table",
        _ => false
    };
}
