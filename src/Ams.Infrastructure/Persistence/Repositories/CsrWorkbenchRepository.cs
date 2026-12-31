using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class CsrWorkbenchRepository : ICsrWorkbenchRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;

    public CsrWorkbenchRepository(ISqlConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<CsrWorkbenchDto> GetWorkbenchAsync(Guid tenantId, Guid userId, bool teamScope, bool canViewAllTeams, Guid? branchId, Guid? teamId, CancellationToken cancellationToken = default)
    {
        const string sql = @"
DECLARE @AvailableTeams TABLE (TeamId uniqueidentifier PRIMARY KEY, TeamName nvarchar(255) NOT NULL);
INSERT INTO @AvailableTeams (TeamId, TeamName)
SELECT t.TeamId, t.TeamName
FROM Agency.Team t
WHERE t.TenantId = @TenantId AND t.IsActive = 1 AND t.IsDeleted = 0
  AND (@CanViewAllTeams = 1 OR EXISTS (
      SELECT 1 FROM IAM.UserTeam m
      WHERE m.TenantId = t.TenantId AND m.UserId = @UserId AND m.TeamId = t.TeamId AND m.IsDeleted = 0
  ));

;WITH QueueItems AS (
    SELECT
        sr.ServiceRequestId AS ItemId,
        CASE
            WHEN sr.RequestTypeCode IN ('CertificateOfInsurance', 'Certificate') THEN 'certificates'
            WHEN sr.RequestTypeCode IN ('Endorsement', 'PolicyChange') THEN 'endorsements'
            WHEN sr.RequestTypeCode IN ('Billing', 'BillingInquiry', 'BillingEnquiry') THEN 'billing-enquiries'
            WHEN sr.RequestTypeCode IN ('Complaint', 'Escalation') THEN 'complaints'
            WHEN sr.RequestTypeCode IN ('FollowUp', 'RenewalFollowUp') THEN 'follow-ups'
            ELSE 'service-requests'
        END AS QueueCode,
        sr.Subject AS Title,
        sr.RequestNumber AS RefNumber,
        sr.AccountId,
        COALESCE(a.AccountName, 'Unknown Account') AS AccountName,
        COALESCE(CASE WHEN ISJSON(sr.Description) = 1 THEN JSON_VALUE(sr.Description, '$.policyNumber') END, '') AS PolicyNumber,
        COALESCE(CASE WHEN ISJSON(sr.Description) = 1 THEN JSON_VALUE(sr.Description, '$.certHolder') END, '') AS CertHolder,
        COALESCE(CASE WHEN ISJSON(sr.Description) = 1 THEN JSON_VALUE(sr.Description, '$.category') END, sr.RequestTypeCode) AS Category,
        COALESCE(CASE WHEN ISJSON(sr.Description) = 1 THEN JSON_VALUE(sr.Description, '$.channel') END, 'Portal') AS Channel,
        sr.AssignedToUserId,
        COALESCE(NULLIF(u.DisplayName, ''), NULLIF(CONCAT(u.FirstName, ' ', u.LastName), ' '), 'Unassigned') AS AssignedTo,
        CASE sr.PriorityCode
            WHEN 'Critical' THEN 'Critical'
            WHEN 'Urgent' THEN 'Urgent'
            WHEN 'High' THEN 'High'
            WHEN 'Low' THEN 'Low'
            WHEN 'Medium' THEN 'Normal'
            ELSE COALESCE(sr.PriorityCode, 'Normal')
        END AS Priority,
        CASE
            WHEN sr.StatusCode IN ('Resolved', 'Closed') THEN 'On Track'
            WHEN DATEDIFF(DAY, sr.CreatedDateUtc, SYSUTCDATETIME()) >= 7 OR sr.PriorityCode IN ('Critical', 'Urgent') AND DATEDIFF(DAY, sr.CreatedDateUtc, SYSUTCDATETIME()) >= 2 THEN 'Breached'
            WHEN DATEDIFF(DAY, sr.CreatedDateUtc, SYSUTCDATETIME()) >= 4 OR sr.PriorityCode = 'High' AND DATEDIFF(DAY, sr.CreatedDateUtc, SYSUTCDATETIME()) >= 2 THEN 'At Risk'
            ELSE 'On Track'
        END AS SlaStatus,
        CASE
            WHEN sr.RequestTypeCode IN ('Complaint', 'Escalation') AND sr.PriorityCode IN ('Critical', 'Urgent') THEN 3
            WHEN sr.RequestTypeCode IN ('Complaint', 'Escalation') OR sr.PriorityCode = 'High' THEN 2
            ELSE 1
        END AS EscalationLevel,
        COALESCE(TRY_CONVERT(DATETIME2, CASE WHEN ISJSON(sr.Description) = 1 THEN JSON_VALUE(sr.Description, '$.dueDate') END), DATEADD(DAY,
            CASE sr.PriorityCode WHEN 'Critical' THEN 1 WHEN 'Urgent' THEN 2 WHEN 'High' THEN 3 ELSE 5 END,
            sr.CreatedDateUtc)) AS DueDate,
        sr.CreatedDateUtc AS CreatedAt,
        DATEDIFF(DAY, sr.CreatedDateUtc, SYSUTCDATETIME()) AS AgeDays,
        COALESCE(TRY_CONVERT(DECIMAL(18,2), CASE WHEN ISJSON(sr.Description) = 1 THEN JSON_VALUE(sr.Description, '$.amount') END), 0) AS Amount,
        COALESCE(CASE WHEN ISJSON(sr.Description) = 1 THEN JSON_VALUE(sr.Description, '$.notes') END, sr.Description) AS Notes,
        CONCAT('/ops/service-requests?searchTerm=', sr.RequestNumber) AS DetailUrl
    FROM OPS.ServiceRequest sr
    LEFT JOIN Client.Account a ON a.AccountId = sr.AccountId AND a.TenantId = sr.TenantId AND a.IsDeleted = 0
    LEFT JOIN IAM.[User] u ON u.UserId = sr.AssignedToUserId AND u.TenantId = sr.TenantId AND u.IsDeleted = 0
    WHERE sr.TenantId = @TenantId
      AND sr.IsDeleted = 0
      AND sr.StatusCode NOT IN ('Resolved', 'Closed')
      AND (@BranchId IS NULL OR EXISTS (
          SELECT 1 FROM Agency.Branch b
          WHERE b.TenantId = sr.TenantId AND b.BranchId = @BranchId AND b.BranchId = u.BranchId
            AND b.IsActive = 1 AND b.IsDeleted = 0
      ))
      AND ((@TeamScope = 0 AND u.UserId = @UserId)
          OR (@TeamScope = 1 AND (
              (@CanViewAllTeams = 1 AND @TeamId IS NULL)
              OR EXISTS (
                  SELECT 1 FROM IAM.UserTeam assignee
                  JOIN @AvailableTeams t ON t.TeamId = assignee.TeamId
                  WHERE assignee.TenantId = sr.TenantId AND assignee.UserId = u.UserId AND assignee.IsDeleted = 0
                    AND (@TeamId IS NULL OR t.TeamId = @TeamId)
              )
          )))
)
SELECT TOP 200 *
FROM QueueItems
ORDER BY
    CASE Priority WHEN 'Critical' THEN 0 WHEN 'Urgent' THEN 1 WHEN 'High' THEN 2 WHEN 'Normal' THEN 3 ELSE 4 END,
    DueDate,
    CreatedAt DESC;

SELECT BranchId AS Id, BranchName AS Name FROM Agency.Branch
WHERE TenantId = @TenantId AND IsActive = 1 AND IsDeleted = 0 ORDER BY BranchName, BranchId;
SELECT TeamId AS Id, TeamName AS Name FROM @AvailableTeams ORDER BY TeamName, TeamId;";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var results = await cn.QueryMultipleAsync(new CommandDefinition(sql, new { tenantId, userId, teamScope, canViewAllTeams, branchId, teamId }, cancellationToken: cancellationToken));
        var items = (await results.ReadAsync<CsrWorkbenchItemDto>()).AsList();
        var branches = (await results.ReadAsync<CsrWorkbenchFilterOptionDto>()).AsList();
        var teams = (await results.ReadAsync<CsrWorkbenchFilterOptionDto>()).AsList();

        var serviceRequests = items.Where(i => i.QueueCode == "service-requests").ToList();
        var endorsements = items.Where(i => i.QueueCode == "endorsements").ToList();
        var certificates = items.Where(i => i.QueueCode == "certificates").ToList();
        var billingEnquiries = items.Where(i => i.QueueCode == "billing-enquiries").ToList();
        var complaints = items.Where(i => i.QueueCode == "complaints").ToList();
        var followUps = items.Where(i => i.QueueCode == "follow-ups").ToList();

        return new CsrWorkbenchDto
        {
            Branches = branches,
            Teams = teams,
            Counts = new CsrWorkbenchCountsDto
            {
                ServiceRequests = serviceRequests.Count,
                Endorsements = endorsements.Count,
                Certificates = certificates.Count,
                BillingEnquiries = billingEnquiries.Count,
                Complaints = complaints.Count,
                FollowUps = followUps.Count,
                OverdueFollowUps = followUps.Count(i => i.DueDate.Date < DateTime.Today),
            },
            ServiceRequests = serviceRequests,
            Endorsements = endorsements,
            Certificates = certificates,
            BillingEnquiries = billingEnquiries,
            Complaints = complaints,
            FollowUps = followUps,
        };
    }
}
