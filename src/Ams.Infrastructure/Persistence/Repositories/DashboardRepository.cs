using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Domain.Enums;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class DashboardRepository : IDashboardRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;
    public DashboardRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    public async Task<DashboardKpiDto> GetKpiAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            DECLARE @Today date = CONVERT(date, SYSUTCDATETIME());
            DECLARE @MonthStart date = DATEFROMPARTS(YEAR(@Today), MONTH(@Today), 1);
            DECLARE @PendingCommissionsAmount decimal(38,2);
            DECLARE @CommissionQuery nvarchar(max) = N'SELECT @Amount = COALESCE(SUM(' +
                CASE WHEN COL_LENGTH(N'Commission.CommissionTransaction', N'CommissionAmount') IS NOT NULL
                    THEN N'CommissionAmount' ELSE N'Amount' END +
                N'), 0) FROM Commission.CommissionTransaction WHERE TenantId = @TenantId AND IsDeleted = 0 AND StatusCode = N''Pending'';';
            EXEC sys.sp_executesql @CommissionQuery, N'@TenantId uniqueidentifier, @Amount decimal(38,2) OUTPUT', @TenantId, @PendingCommissionsAmount OUTPUT;

            SELECT
                (SELECT COUNT(*) FROM Core.Tenant WHERE TenantId = @TenantId AND IsDeleted = 0) AS TotalTenants,
                (SELECT COUNT(*) FROM IAM.[User] WHERE TenantId = @TenantId AND IsDeleted = 0 AND IsActive = 1) AS TotalUsers,
                (SELECT COUNT(*) FROM CRM.Lead WHERE TenantId = @TenantId AND IsDeleted = 0
                    AND StatusCodeId NOT IN (@Converted, @Disqualified)) AS OpenLeads,
                (SELECT COUNT(*) FROM Client.Account WHERE TenantId = @TenantId AND IsDeleted = 0 AND StatusCode = N'Active') AS ActiveAccounts,
                (SELECT COUNT(*) FROM CRM.Opportunity WHERE TenantId = @TenantId AND IsDeleted = 0 AND StatusCodeId = @OpenOpportunity) AS OpenOpportunities,
                (SELECT COUNT(*) FROM OPS.Engagement WHERE TenantId = @TenantId AND IsDeleted = 0 AND StatusCode = N'Active') AS ActiveEngagements,
                (SELECT COALESCE(SUM(BalanceAmount), 0) FROM Billing.Invoice WHERE TenantId = @TenantId AND IsDeleted = 0
                    AND BalanceAmount > 0) AS OutstandingInvoicesAmount,
                (SELECT COALESCE(SUM(Amount), 0) FROM Billing.Payment WHERE TenantId = @TenantId AND IsDeleted = 0
                    AND StatusCode IN (N'Applied', N'Cleared', N'Paid') AND PaymentDate >= @MonthStart AND PaymentDate <= @Today) AS CollectedThisMonthAmount,
                (SELECT COUNT(*) FROM IAM.AccessRequest ar
                    INNER JOIN IAM.[User] rb ON rb.UserId = ar.RequestedByUserId AND rb.TenantId = ar.TenantId
                    INNER JOIN IAM.[User] rf ON rf.UserId = ar.RequestedForUserId AND rf.TenantId = ar.TenantId
                    WHERE ar.TenantId = @TenantId AND ar.IsDeleted = 0 AND ar.StatusCode = N'InReview') AS PendingApprovals,
                (SELECT COUNT(*) FROM OPS.IssueTracker WHERE TenantId = @TenantId AND IsDeleted = 0 AND StatusCode = N'Open') AS OpenIssues,
                @PendingCommissionsAmount AS PendingCommissionsAmount,
                (SELECT COUNT(*) FROM DMS.Document WHERE TenantId = @TenantId AND IsDeleted = 0) AS TotalDocuments;
            """;

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleAsync<DashboardKpiDto>(new CommandDefinition(sql, new
        {
            TenantId = tenantId,
            Converted = (int)LeadStatus.Converted,
            Disqualified = (int)LeadStatus.Disqualified,
            OpenOpportunity = (int)OpportunityStatus.Open
        }, cancellationToken: cancellationToken));
    }
}
