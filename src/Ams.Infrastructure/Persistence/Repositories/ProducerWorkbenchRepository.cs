using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class ProducerWorkbenchRepository : IProducerWorkbenchRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;

    public ProducerWorkbenchRepository(ISqlConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<ProducerWorkbenchDto> GetWorkbenchAsync(Guid tenantId, Guid? userId, CancellationToken cancellationToken = default)
    {
        // ── Goal ──────────────────────────────────────────────────────────────
        const string goalSql = @"
;WITH PolicyTerms AS (
    SELECT pt.PolicyId, pt.WrittenPremium, pt.TransactionTypeCode
    FROM Policy.PolicyTerm pt
    JOIN Submissions.BoundPolicy bp ON bp.TenantId = pt.TenantId AND bp.PolicyId = pt.PolicyId AND bp.IsDeleted = 0
    OUTER APPLY (
        SELECT TOP 1 pa.ProducerId FROM Policy.PolicyAssignment pa
        WHERE pa.TenantId = pt.TenantId AND pa.PolicyId = pt.PolicyId AND pa.IsDeleted = 0
        ORDER BY pa.CreatedDateUtc DESC, pa.PolicyAssignmentId DESC
    ) assignment
    WHERE pt.TenantId = @TenantId AND pt.IsDeleted = 0
      AND pt.EffectiveDate >= DATEFROMPARTS(YEAR(SYSUTCDATETIME()), 1, 1)
      AND pt.EffectiveDate <= CAST(SYSUTCDATETIME() AS date)
      AND (@UserId IS NULL OR assignment.ProducerId = @UserId)
)
SELECT
    ISNULL((SELECT SUM(WrittenPremium) FROM PolicyTerms), 0) AS WrittenPremium,
    (SELECT COUNT(DISTINCT PolicyId) FROM PolicyTerms WHERE TransactionTypeCode = N'NewBusiness') AS NewPolicies,
    ISNULL((SELECT SUM(o.EstimatedAmount)
            FROM CRM.Opportunity o
            WHERE o.TenantId = @TenantId AND o.IsDeleted = 0 AND o.StatusCodeId = 1
              AND (@UserId IS NULL OR o.OwnerUserId = @UserId)), 0)        AS PipelineValue,
    (SELECT COUNT(1)
     FROM Core.Notification n
     WHERE n.TenantId = @TenantId AND n.IsDeleted = 0 AND n.IsRead = 0
       AND (@UserId IS NULL OR n.RecipientUserId = @UserId))               AS UnreadMessages;";

        // ── KPI counts ─────────────────────────────────────────────────────────
        const string kpiSql = @"
SELECT
    (SELECT COUNT(1) FROM CRM.Lead
     WHERE TenantId = @TenantId AND IsDeleted = 0 AND StatusCodeId NOT IN (3,4,5)
       AND (@UserId IS NULL OR AssignedToUserId = @UserId))                    AS AssignedLeads,
    (SELECT COUNT(1) FROM CRM.Lead
     WHERE TenantId = @TenantId AND IsDeleted = 0 AND StatusCodeId NOT IN (3,4,5)
       AND Score >= 70
       AND (@UserId IS NULL OR AssignedToUserId = @UserId))                    AS HotLeads,
    (SELECT COUNT(1) FROM CRM.Opportunity
     WHERE TenantId = @TenantId AND IsDeleted = 0 AND StatusCodeId = 1
       AND (@UserId IS NULL OR OwnerUserId = @UserId))                         AS OpenOpportunities,
    ISNULL((SELECT SUM(EstimatedAmount) FROM CRM.Opportunity
     WHERE TenantId = @TenantId AND IsDeleted = 0 AND StatusCodeId = 1
       AND (@UserId IS NULL OR OwnerUserId = @UserId)), 0)                     AS OppsPremium,
    (SELECT COUNT(1) FROM CRM.Quote q
     JOIN Client.Account a ON a.AccountId = q.AccountId
     WHERE q.TenantId = @TenantId AND q.IsDeleted = 0 AND q.StatusCode = 'Presented'
       AND (@UserId IS NULL OR q.CreatedByUserId = @UserId))                   AS QuoteFollowups,
    (SELECT COUNT(1) FROM CRM.Quote q
     WHERE q.TenantId = @TenantId AND q.IsDeleted = 0 AND q.StatusCode = 'Presented'
       AND q.ValidUntilDate < CAST(GETUTCDATE() AS DATE)
       AND (@UserId IS NULL OR q.CreatedByUserId = @UserId))                   AS OverdueQuotes,
    (SELECT COUNT(1) FROM Core.Notification n
     WHERE n.TenantId = @TenantId AND n.IsDeleted = 0 AND n.IsRead = 0
       AND (@UserId IS NULL OR n.RecipientUserId = @UserId))                   AS UnreadMessages;";

        // ── Leads ──────────────────────────────────────────────────────────────
        const string leadsSql = @"
SELECT TOP 50
    l.LeadId, l.LeadNumber, l.FirstName, l.LastName, l.AccountName,
    l.Email, l.Phone, l.InterestedService, l.Score, l.PriorityCode, l.SourceCode,
    l.StatusCodeId, l.CreatedDateUtc,
    (SELECT MAX(la.ActivityDate) FROM CRM.LeadActivity la
     WHERE la.LeadId = l.LeadId AND la.IsDeleted = 0) AS LastActivityDate,
    (SELECT TOP 1 la.Subject FROM CRM.LeadActivity la
     WHERE la.LeadId = l.LeadId AND la.IsDeleted = 0 AND la.IsCompleted = 0
     ORDER BY la.ActivityDate ASC) AS NextAction,
    (SELECT TOP 1 CAST(la.ActivityDate AS DATETIME) FROM CRM.LeadActivity la
     WHERE la.LeadId = l.LeadId AND la.IsDeleted = 0 AND la.IsCompleted = 0
     ORDER BY la.ActivityDate ASC) AS NextActionDate
FROM CRM.Lead l
WHERE l.TenantId = @TenantId AND l.IsDeleted = 0
  AND l.StatusCodeId NOT IN (3, 4, 5)
  AND (@UserId IS NULL OR l.AssignedToUserId = @UserId)
ORDER BY l.Score DESC, l.CreatedDateUtc DESC;";

        // ── Opportunities ──────────────────────────────────────────────────────
        const string oppsSql = @"
SELECT TOP 50
    o.OpportunityId, o.AccountId, o.OpportunityNumber, o.OpportunityName,
    a.AccountName, o.EstimatedAmount, o.WinProbability,
    o.ForecastCategoryCode AS StageName, o.ForecastCategoryCode,
    o.CloseDate, o.StatusCodeId,
    (SELECT MAX(la.ActivityDate) FROM CRM.LeadActivity la
     WHERE la.OpportunityId = o.OpportunityId AND la.IsDeleted = 0) AS LastActivityDate,
    (SELECT TOP 1 la.Subject FROM CRM.LeadActivity la
     WHERE la.OpportunityId = o.OpportunityId AND la.IsDeleted = 0 AND la.IsCompleted = 0
     ORDER BY la.ActivityDate ASC) AS NextAction
FROM CRM.Opportunity o
LEFT JOIN Client.Account a ON a.AccountId = o.AccountId
WHERE o.TenantId = @TenantId AND o.IsDeleted = 0 AND o.StatusCodeId = 1
  AND (@UserId IS NULL OR o.OwnerUserId = @UserId)
ORDER BY o.EstimatedAmount DESC;";

        // ── Quote Follow-ups ───────────────────────────────────────────────────
        const string quotesSql = @"
SELECT TOP 50
    q.QuoteId, q.AccountId, q.OpportunityId, q.QuoteNumber, a.AccountName, o.OpportunityName,
    q.TotalAmount, q.ValidUntilDate, q.StatusCode, q.CreatedDateUtc
FROM CRM.Quote q
LEFT JOIN Client.Account   a ON a.AccountId     = q.AccountId
LEFT JOIN CRM.Opportunity  o ON o.OpportunityId = q.OpportunityId
WHERE q.TenantId = @TenantId AND q.IsDeleted = 0 AND q.StatusCode = 'Presented'
  AND (@UserId IS NULL OR q.CreatedByUserId = @UserId)
ORDER BY q.ValidUntilDate ASC;";

        // ── Renewals ───────────────────────────────────────────────────────────
        const string renewalsSql = @"
SELECT prc.RenewalCallId, prc.TenantId, prc.AccountId, prc.CallNumber, prc.AccountName,
       prc.PolicyNumber, prc.LineOfBusiness, prc.CurrentPremium,
       CAST(prc.ExpirationDate AS datetime2) AS ExpirationDate,
       CAST(prc.DueDate AS datetime2) AS DueDate,
       prc.StatusCode, prc.PriorityCode, prc.LastContactDateUtc, prc.NextAction
FROM OPS.ProducerRenewalCall prc
WHERE prc.TenantId = @TenantId AND prc.IsDeleted = 0 AND prc.StatusCode <> N'Completed'
  AND (@UserId IS NULL OR prc.AssignedProducerUserId = @UserId)
ORDER BY prc.DueDate, prc.ExpirationDate, prc.RenewalCallId;";

        // ── Notifications (messages) ───────────────────────────────────────────
        const string msgsSql = @"
SELECT TOP 30
    n.NotificationId, n.Subject, n.Body, n.ChannelCode,
    n.EntityName, n.EntityId, n.IsRead, n.CreatedDateUtc
FROM Core.Notification n
WHERE n.TenantId = @TenantId AND n.IsDeleted = 0
  AND (@UserId IS NULL OR n.RecipientUserId = @UserId)
ORDER BY n.IsRead ASC, n.CreatedDateUtc DESC;";

        // ── Cross-sell opportunities ───────────────────────────────────────────
        const string crossSellSql = @"
SELECT m.OpportunityId, m.AccountName, m.OpportunityType AS TargetLob, m.StatusCode,
       m.EstimatedPremium AS OppPremium, CAST(m.Score AS float) AS Score,
       m.TriggerSignal AS Reason, m.LastContactDate AS LastContact
FROM Marketing.CrossSellOpportunity m
WHERE m.TenantId = @TenantId AND m.IsDeleted = 0 AND m.StatusCode <> N'Dismissed'
  AND (@UserId IS NULL OR EXISTS (
      SELECT 1 FROM IAM.[User] u
      WHERE u.TenantId = m.TenantId AND u.UserId = @UserId AND u.IsDeleted = 0
        AND (m.Producer = u.DisplayName OR m.Producer = u.UserName)))
ORDER BY m.Score DESC, m.AccountName, m.OpportunityId;";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var p = new { TenantId = tenantId, UserId = userId };

        var goal     = await cn.QuerySingleAsync<WorkbenchGoalDto>(
                           new CommandDefinition(goalSql, p, cancellationToken: cancellationToken));
        var counts   = await cn.QuerySingleAsync<WorkbenchKpiCountsDto>(
                           new CommandDefinition(kpiSql, p, cancellationToken: cancellationToken));
        var leads    = (await cn.QueryAsync<WorkbenchLeadDto>(
                           new CommandDefinition(leadsSql, p, cancellationToken: cancellationToken))).AsList();
        var opps     = (await cn.QueryAsync<WorkbenchOpportunityDto>(
                           new CommandDefinition(oppsSql, p, cancellationToken: cancellationToken))).AsList();
        var quotes   = (await cn.QueryAsync<WorkbenchQuoteFollowupDto>(
                           new CommandDefinition(quotesSql, p, cancellationToken: cancellationToken))).AsList();
        var renewals = (await cn.QueryAsync<ProducerRenewalCallDto>(
                           new CommandDefinition(renewalsSql, p, cancellationToken: cancellationToken))).AsList();
        var msgs     = (await cn.QueryAsync<WorkbenchNotificationDto>(
                           new CommandDefinition(msgsSql, p, cancellationToken: cancellationToken))).AsList();
        var crossSell = (await cn.QueryAsync<WorkbenchCrossSellDto>(
                            new CommandDefinition(crossSellSql, p, cancellationToken: cancellationToken))).AsList();

        // Sync unread count between goal and counts
        goal.UnreadMessages   = counts.UnreadMessages;
        counts.RenewalCallList   = renewals.Count;
        var today = DateTime.UtcNow.Date;
        counts.RenewalsThisMonth = renewals.Count(r => r.ExpirationDate.Year == today.Year && r.ExpirationDate.Month == today.Month);
        counts.CrossSellList     = crossSell.Count;
        counts.CrossSellPremium  = crossSell.Sum(c => c.OppPremium);

        return new ProducerWorkbenchDto
        {
            Goal            = goal,
            Counts          = counts,
            MyLeads         = leads,
            MyOpportunities = opps,
            QuoteFollowups  = quotes,
            RenewalCallList = renewals,
            CrossSellList   = crossSell,
            Messages        = msgs,
        };
    }

    public async Task<ProducerRenewalCallListDto> GetRenewalCallsAsync(Guid tenantId, Guid? userId, string? statusCode = null, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SELECT
    COUNT(1) AS TotalCalls,
    SUM(CASE WHEN prc.StatusCode <> N'Completed' AND CONVERT(date, prc.DueDate) = CONVERT(date, SYSUTCDATETIME()) THEN 1 ELSE 0 END) AS DueToday,
    SUM(CASE WHEN prc.StatusCode <> N'Completed' AND CONVERT(date, prc.DueDate) < CONVERT(date, SYSUTCDATETIME()) THEN 1 ELSE 0 END) AS Overdue,
    SUM(CASE WHEN prc.PriorityCode = N'High' AND prc.StatusCode <> N'Completed' THEN 1 ELSE 0 END) AS HighPriority,
    SUM(CASE WHEN prc.StatusCode = N'Completed' THEN 1 ELSE 0 END) AS Completed,
    ISNULL(SUM(CASE WHEN prc.StatusCode <> N'Completed' THEN prc.CurrentPremium ELSE 0 END), 0) AS PremiumAtRisk
FROM OPS.ProducerRenewalCall prc
WHERE prc.TenantId = @TenantId
  AND prc.IsDeleted = 0
  AND (@UserId IS NULL OR prc.AssignedProducerUserId = @UserId)
  AND (@StatusCode IS NULL OR @StatusCode = N'' OR prc.StatusCode = @StatusCode);

SELECT TOP 200
    prc.RenewalCallId, prc.TenantId, prc.AgreementRenewalId, prc.AgreementId, prc.AccountId,
    prc.AssignedProducerUserId, prc.CallNumber, prc.AccountName, prc.PolicyNumber, prc.LineOfBusiness,
    prc.CurrentPremium, CAST(prc.ExpirationDate AS DATETIME2) AS ExpirationDate, CAST(prc.DueDate AS DATETIME2) AS DueDate,
    prc.StatusCode, prc.PriorityCode, prc.OutcomeCode, prc.LastContactDateUtc, prc.NextAction, prc.Notes,
    prc.CreatedDateUtc, prc.ModifiedDateUtc
FROM OPS.ProducerRenewalCall prc
WHERE prc.TenantId = @TenantId
  AND prc.IsDeleted = 0
  AND (@UserId IS NULL OR prc.AssignedProducerUserId = @UserId)
  AND (@StatusCode IS NULL OR @StatusCode = N'' OR prc.StatusCode = @StatusCode)
ORDER BY
    CASE WHEN prc.StatusCode = N'Completed' THEN 1 ELSE 0 END,
    CASE prc.PriorityCode WHEN N'High' THEN 0 WHEN N'Medium' THEN 1 ELSE 2 END,
    prc.DueDate,
    prc.ExpirationDate,
    prc.SortOrder;";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql, new
        {
            TenantId = tenantId,
            UserId = userId,
            StatusCode = string.IsNullOrWhiteSpace(statusCode) ? null : statusCode.Trim()
        }, cancellationToken: cancellationToken));

        var summary = await multi.ReadSingleAsync<ProducerRenewalCallSummaryDto>();
        var items = (await multi.ReadAsync<ProducerRenewalCallDto>()).AsList();

        return new ProducerRenewalCallListDto
        {
            Summary = summary,
            Items = items
        };
    }

    public async Task<ProducerRenewalCallDto?> GetRenewalCallAsync(Guid tenantId, Guid renewalKey, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SELECT TOP 1
    prc.RenewalCallId, prc.TenantId, prc.AgreementRenewalId, prc.AgreementId, prc.AccountId,
    prc.AssignedProducerUserId, prc.CallNumber, prc.AccountName, prc.PolicyNumber, prc.LineOfBusiness,
    prc.CurrentPremium, CAST(prc.ExpirationDate AS DATETIME2) AS ExpirationDate, CAST(prc.DueDate AS DATETIME2) AS DueDate,
    prc.StatusCode, prc.PriorityCode, prc.OutcomeCode, prc.LastContactDateUtc, prc.NextAction, prc.Notes,
    prc.CreatedDateUtc, prc.ModifiedDateUtc
FROM OPS.ProducerRenewalCall prc
WHERE prc.TenantId = @TenantId
  AND prc.IsDeleted = 0
  AND (prc.RenewalCallId = @RenewalKey OR prc.AgreementRenewalId = @RenewalKey)
ORDER BY
    CASE WHEN prc.RenewalCallId = @RenewalKey THEN 0 ELSE 1 END,
    prc.CreatedDateUtc DESC;";

        if (renewalKey == Guid.Empty)
        {
            throw new InvalidOperationException("A renewal call record is required.");
        }

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleOrDefaultAsync<ProducerRenewalCallDto>(new CommandDefinition(sql, new
        {
            TenantId = tenantId,
            RenewalKey = renewalKey
        }, cancellationToken: cancellationToken));
    }

    public async Task UpdateRenewalCallAsync(Guid renewalCallId, UpdateProducerRenewalCallRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
UPDATE OPS.ProducerRenewalCall
SET StatusCode = @StatusCode,
    PriorityCode = @PriorityCode,
    OutcomeCode = @OutcomeCode,
    LastContactDateUtc = @LastContactDateUtc,
    NextAction = @NextAction,
    Notes = @Notes,
    ModifiedDateUtc = SYSUTCDATETIME(),
    ModifiedByUserId = @ModifiedByUserId
WHERE RenewalCallId = @RenewalCallId
  AND IsDeleted = 0;";

        if (renewalCallId == Guid.Empty)
        {
            throw new InvalidOperationException("A renewal call record is required.");
        }

        if (string.IsNullOrWhiteSpace(request.StatusCode))
        {
            throw new InvalidOperationException("Renewal call status is required.");
        }

        if (string.IsNullOrWhiteSpace(request.PriorityCode))
        {
            throw new InvalidOperationException("Renewal call priority is required.");
        }

        if (string.IsNullOrWhiteSpace(request.NextAction))
        {
            throw new InvalidOperationException("Renewal call next action is required.");
        }

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            RenewalCallId = renewalCallId,
            StatusCode = request.StatusCode.Trim(),
            PriorityCode = request.PriorityCode.Trim(),
            OutcomeCode = string.IsNullOrWhiteSpace(request.OutcomeCode) ? null : request.OutcomeCode.Trim(),
            LastContactDateUtc = request.LastContactDateUtc,
            NextAction = request.NextAction.Trim(),
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            request.ModifiedByUserId
        }, cancellationToken: cancellationToken));

        if (affected == 0)
        {
            throw new InvalidOperationException("Renewal call was not found or has already been removed.");
        }
    }

    public async Task<string> GetNextLeadNumberAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SELECT ISNULL(MAX(CAST(SUBSTRING(LeadNumber, 5, 10) AS INT)), 0) + 1
FROM CRM.Lead
WHERE TenantId = @TenantId AND LeadNumber LIKE 'LDN-%';";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var seq = await cn.ExecuteScalarAsync<int>(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: cancellationToken));
        return $"LDN-{seq:D4}";
    }

    public async Task LogContactAsync(ProducerWorkbenchLogContactRequest request, CancellationToken cancellationToken = default)
    {
        if (request.TenantId == Guid.Empty)
        {
            throw new InvalidOperationException("Tenant is required to log contact.");
        }

        if (request.ItemId == Guid.Empty)
        {
            throw new InvalidOperationException("A workbench record is required to log contact.");
        }

        if (string.IsNullOrWhiteSpace(request.ItemType))
        {
            throw new InvalidOperationException("Workbench record type is required to log contact.");
        }

        var itemType = request.ItemType.Trim();
        var activityType = request.ContactMethod.Trim();
        var subject = request.Subject.Trim();
        var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        var outcome = string.IsNullOrWhiteSpace(request.OutcomeCode) ? null : request.OutcomeCode.Trim();

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        const string optionsSql = @"
SELECT CASE WHEN EXISTS (
    SELECT 1 FROM CRM.LeadActivityType
    WHERE TenantId = @TenantId AND ActivityTypeCode = @ActivityType AND IsActive = 1 AND IsDeleted = 0
) AND (@Outcome IS NULL OR EXISTS (
    SELECT 1 FROM CRM.LeadActivityOutcome
    WHERE TenantId = @TenantId AND ActivityTypeCode = @ActivityType AND OutcomeCode = @Outcome AND IsActive = 1 AND IsDeleted = 0
)) THEN 1 ELSE 0 END;";
        if (await cn.ExecuteScalarAsync<int>(new CommandDefinition(optionsSql, new { request.TenantId, ActivityType = activityType, Outcome = outcome }, cancellationToken: cancellationToken)) == 0)
        {
            throw new InvalidOperationException("Select an active CRM activity type and a valid outcome for that type.");
        }

        if (itemType.Equals("Lead", StringComparison.OrdinalIgnoreCase))
        {
            await EnsureLeadExistsAsync(cn, request.TenantId, request.ItemId, cancellationToken);
            await InsertLeadActivityAsync(cn, request.TenantId, request.ItemId, null, activityType, subject, notes, outcome, request.DurationMinutes, request.CreatedByUserId, cancellationToken);
            return;
        }

        if (itemType.Equals("Opportunity", StringComparison.OrdinalIgnoreCase))
        {
            await EnsureOpportunityExistsAsync(cn, request.TenantId, request.ItemId, cancellationToken);
            await InsertLeadActivityAsync(cn, request.TenantId, null, request.ItemId, activityType, subject, notes, outcome, request.DurationMinutes, request.CreatedByUserId, cancellationToken);
            return;
        }

        var accountId = itemType switch
        {
            _ when itemType.Equals("Quote", StringComparison.OrdinalIgnoreCase) => await ResolveQuoteAccountIdAsync(cn, request.TenantId, request.ItemId, cancellationToken),
            _ when itemType.Equals("Renewal", StringComparison.OrdinalIgnoreCase) => await ResolveRenewalAccountIdAsync(cn, request.TenantId, request.ItemId, cancellationToken),
            _ when itemType.Equals("CrossSell", StringComparison.OrdinalIgnoreCase) || itemType.Equals("Cross-sell", StringComparison.OrdinalIgnoreCase) => request.ItemId,
            _ => null
        };

        if (!accountId.HasValue)
        {
            throw new InvalidOperationException($"Unable to resolve an account for {itemType} contact logging.");
        }

        await InsertAccountActivityAsync(cn, request.TenantId, accountId.Value, activityType, subject, notes, outcome, request.DurationMinutes, request.CreatedByUserId, cancellationToken);
    }

    private static async Task EnsureLeadExistsAsync(System.Data.IDbConnection cn, Guid tenantId, Guid leadId, CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT COUNT(1)
FROM CRM.Lead
WHERE TenantId = @TenantId AND LeadId = @LeadId AND IsDeleted = 0;";

        var exists = await cn.ExecuteScalarAsync<int>(new CommandDefinition(sql, new { TenantId = tenantId, LeadId = leadId }, cancellationToken: cancellationToken));
        if (exists == 0)
        {
            throw new InvalidOperationException("Lead was not found or has already been removed.");
        }
    }

    private static async Task EnsureOpportunityExistsAsync(System.Data.IDbConnection cn, Guid tenantId, Guid opportunityId, CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT COUNT(1)
FROM CRM.Opportunity
WHERE TenantId = @TenantId AND OpportunityId = @OpportunityId AND IsDeleted = 0;";

        var exists = await cn.ExecuteScalarAsync<int>(new CommandDefinition(sql, new { TenantId = tenantId, OpportunityId = opportunityId }, cancellationToken: cancellationToken));
        if (exists == 0)
        {
            throw new InvalidOperationException("Opportunity was not found or has already been removed.");
        }
    }

    private static async Task InsertLeadActivityAsync(
        System.Data.IDbConnection cn,
        Guid tenantId,
        Guid? leadId,
        Guid? opportunityId,
        string activityType,
        string subject,
        string? notes,
        string? outcome,
        int? durationMinutes,
        Guid? createdByUserId,
        CancellationToken cancellationToken)
    {
        const string sql = @"
INSERT INTO CRM.LeadActivity
(
    ActivityId, TenantId, LeadId, OpportunityId, ActivityTypeCode,
    Subject, Notes, ActivityDate, DurationMinutes, OutcomeCode,
    IsCompleted, CreatedByUserId, CreatedDateUtc, IsDeleted
)
VALUES
(
    NEWID(), @TenantId, @LeadId, @OpportunityId, @ActivityTypeCode,
    @Subject, @Notes, SYSUTCDATETIME(), @DurationMinutes, @OutcomeCode,
    1, @CreatedByUserId, SYSUTCDATETIME(), 0
);";

        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            TenantId = tenantId,
            LeadId = leadId,
            OpportunityId = opportunityId,
            ActivityTypeCode = activityType,
            Subject = subject,
            Notes = notes,
            DurationMinutes = durationMinutes,
            OutcomeCode = outcome,
            CreatedByUserId = createdByUserId
        }, cancellationToken: cancellationToken));
    }

    private static async Task InsertAccountActivityAsync(
        System.Data.IDbConnection cn,
        Guid tenantId,
        Guid accountId,
        string activityType,
        string subject,
        string? notes,
        string? outcome,
        int? durationMinutes,
        Guid? createdByUserId,
        CancellationToken cancellationToken)
    {
        const string sql = @"
INSERT INTO Client.AccountActivity
(
    ActivityId, TenantId, AccountId, ActivityType, [Subject], Notes,
    OccurredAtUtc, Outcome, DurationMinutes, CreatedDateUtc, CreatedByUserId, IsDeleted
)
VALUES
(
    NEWID(), @TenantId, @AccountId, @ActivityType, @Subject, @Notes,
    SYSUTCDATETIME(), @Outcome, @DurationMinutes, SYSUTCDATETIME(), @CreatedByUserId, 0
);";

        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            TenantId = tenantId,
            AccountId = accountId,
            ActivityType = activityType,
            Subject = subject,
            Notes = notes,
            Outcome = outcome,
            DurationMinutes = durationMinutes,
            CreatedByUserId = createdByUserId
        }, cancellationToken: cancellationToken));
    }

    private static async Task<Guid?> ResolveQuoteAccountIdAsync(System.Data.IDbConnection cn, Guid tenantId, Guid quoteId, CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT q.AccountId
FROM CRM.Quote q
WHERE q.TenantId = @TenantId AND q.QuoteId = @QuoteId AND q.IsDeleted = 0;";

        return await cn.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(sql, new { TenantId = tenantId, QuoteId = quoteId }, cancellationToken: cancellationToken));
    }

    private static async Task<Guid?> ResolveRenewalAccountIdAsync(System.Data.IDbConnection cn, Guid tenantId, Guid renewalId, CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT a.AccountId
FROM OPS.ProducerRenewalCall prc
JOIN Client.Account a ON a.AccountId = prc.AccountId AND a.TenantId = prc.TenantId AND a.IsDeleted = 0
WHERE prc.TenantId = @TenantId AND prc.RenewalCallId = @RenewalId AND prc.IsDeleted = 0;";

        return await cn.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(sql, new { TenantId = tenantId, RenewalId = renewalId }, cancellationToken: cancellationToken));
    }

}
