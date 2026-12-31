using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.RenewalRetention;
using Ams.Application.Common.Time;
using System.Text.Json;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class RenewalRetentionRepository : IRenewalRetentionRepository
{
    private const string CaseColumns = @"RetentionCaseId, TenantId, PolicyId, AccountId, SourcePolicyTermId, RenewalOpportunityId, RenewalSubmissionId, RenewalPolicyBindTransactionId, ResultPolicyId, ResultPolicyTermId, InitiationSourceCode, InitiatedDateUtc, CompletedDateUtc, AccountName, PolicyNumber, LineOfBusiness, Carrier, Producer, Csr,
        ExpirationDate, CurrentPremium, ProposedPremium, RetentionProbability, RiskScore, Stage, Priority, OutreachStatus, Sentiment,
        RiskDrivers, NextBestAction, NextActionDueDate, LastTouchDateUtc, AssignedToUserId, AssignedToName, IsEscalated, IsAtRisk, IsSaved";

    private readonly ISqlConnectionFactory _connectionFactory;
    private readonly TimeProvider _timeProvider;

    public RenewalRetentionRepository(ISqlConnectionFactory connectionFactory, TimeProvider? timeProvider = null)
    {
        _connectionFactory = connectionFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<RenewalRetentionCenterDto> GetCenterAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SELECT RetentionCaseId, TenantId, PolicyId, AccountId, SourcePolicyTermId, RenewalOpportunityId, RenewalSubmissionId, RenewalPolicyBindTransactionId, ResultPolicyId, ResultPolicyTermId, InitiationSourceCode, InitiatedDateUtc, CompletedDateUtc, AccountName, PolicyNumber, LineOfBusiness, Carrier, Producer, Csr,
       ExpirationDate, CurrentPremium, ProposedPremium, RetentionProbability, RiskScore, Stage, Priority, OutreachStatus, Sentiment,
       RiskDrivers, NextBestAction, NextActionDueDate, LastTouchDateUtc, AssignedToUserId, AssignedToName, IsEscalated, IsAtRisk, IsSaved
FROM Renewal.RetentionCase
WHERE TenantId = @TenantId AND IsDeleted = 0
ORDER BY IsEscalated DESC, IsAtRisk DESC, ExpirationDate, RiskScore DESC;

SELECT RetentionActivityId, TenantId, RetentionCaseId, ActivityType, Subject, Outcome, Notes, ActivityDateUtc, CreatedByName
FROM Renewal.RetentionActivity
WHERE TenantId = @TenantId AND IsDeleted = 0
ORDER BY ActivityDateUtc DESC;

SELECT RetentionOfferId, TenantId, RetentionCaseId, OfferName, OfferType, PremiumImpact, RetentionLift, Status, PresentedDateUtc, AcceptedDateUtc, Notes
FROM Renewal.RetentionOffer
WHERE TenantId = @TenantId AND IsDeleted = 0
ORDER BY CreatedDateUtc DESC;

SELECT WorkflowOptionId, OptionGroupCode, OptionCode, DisplayName, Description, IsDefault, SortOrder
FROM Renewal.WorkflowOption
WHERE TenantId = @TenantId AND IsActive = 1 AND IsDeleted = 0
ORDER BY OptionGroupCode, SortOrder, DisplayName;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: cancellationToken));
        return new RenewalRetentionCenterDto
        {
            Cases = (await multi.ReadAsync<RenewalRetentionCaseDto>()).AsList(),
            Activities = (await multi.ReadAsync<RenewalRetentionActivityDto>()).AsList(),
            Offers = (await multi.ReadAsync<RenewalRetentionOfferDto>()).AsList(),
            Options = (await multi.ReadAsync<RenewalWorkflowOptionDto>()).AsList()
        };
    }

    public async Task<RenewalInitiationResultDto> InitiateEligibleAsync(InitiateEligibleRenewalsRequest request, CancellationToken cancellationToken = default)
    {
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var tenants = await cn.QueryAsync<BusinessTimeZone>(new CommandDefinition("SELECT t.TenantId,t.TimeZoneId FROM Core.Tenant t JOIN Renewal.AutomationSetting s ON s.TenantId=t.TenantId AND s.IsEnabled=1 AND s.IsDeleted=0 WHERE t.IsDeleted=0 AND (@TenantId IS NULL OR t.TenantId=@TenantId);", new { request.TenantId }, cancellationToken: cancellationToken));
        var businessDates = tenants.Select(t => new { t.TenantId, Today = EnterpriseTime.BusinessDate(now, t.TimeZoneId) }).ToArray();
        const string sql = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;

DECLARE @Eligible INT = 0;
DECLARE @Created INT = 0;
DECLARE @Now DATETIME2 = @NowUtc;
DECLARE @Candidates TABLE
(
    TenantId UNIQUEIDENTIFIER, PolicyId UNIQUEIDENTIFIER, PolicyTermId UNIQUEIDENTIFIER, AccountId UNIQUEIDENTIFIER,
    AccountName NVARCHAR(200), PolicyNumber NVARCHAR(80), LineOfBusiness NVARCHAR(100), CarrierName NVARCHAR(200),
    ExpirationDate DATE, CurrentPremium DECIMAL(18,2), AssignedToUserId UNIQUEIDENTIFIER, AssignedToName NVARCHAR(160),
    StageCode NVARCHAR(40), PriorityCode NVARCHAR(20), CsrName NVARCHAR(160), OutreachCode NVARCHAR(40), SentimentCode NVARCHAR(40)
);

INSERT INTO @Candidates
SELECT TOP (COALESCE(@MaxCases, 500)) bp.TenantId, bp.PolicyId, pt.PolicyTermId, bp.AccountId,
       a.AccountName, bp.PolicyNumber, COALESCE(pl.LineOfBusinessName, pl.LineOfBusinessCode, bp.LineOfBusiness, s.LineOfBusiness, N''),
       COALESCE(ac.CarrierName, c.CarrierName, N''), pt.ExpirationDate, COALESCE(pt.AnnualizedPremium, pt.WrittenPremium, bp.AnnualPremium),
       pa.ProducerId, COALESCE(NULLIF(pa.ProducerName,N''), u.DisplayName), setting.DefaultStageCode, setting.DefaultPriorityCode,
       COALESCE(NULLIF(pa.CsrName,N''), csr.DisplayName), outreach.OptionCode, sentiment.OptionCode
FROM Policy.PolicyTerm pt
INNER JOIN Submissions.BoundPolicy bp ON bp.PolicyId = pt.PolicyId AND bp.TenantId = pt.TenantId AND bp.IsDeleted = 0
INNER JOIN Renewal.AutomationSetting setting ON setting.TenantId = pt.TenantId AND setting.IsEnabled = 1 AND setting.IsDeleted = 0
INNER JOIN Client.Account a ON a.AccountId = bp.AccountId AND a.TenantId = bp.TenantId AND a.IsDeleted = 0
INNER JOIN OPENJSON(@BusinessDatesJson) WITH(TenantId UNIQUEIDENTIFIER,Today DATE) business ON business.TenantId=pt.TenantId
LEFT JOIN Submissions.Submission s ON s.TenantId=bp.TenantId AND s.SubmissionId = bp.SubmissionId AND s.IsDeleted = 0
LEFT JOIN Agency.Carrier ac ON ac.TenantId=bp.TenantId AND ac.CarrierId=bp.CarrierId AND ac.IsDeleted=0
LEFT JOIN Core.Carrier c ON c.TenantId=bp.TenantId AND c.CarrierId=bp.CarrierId AND c.IsDeleted=0
CROSS APPLY (SELECT TOP (1) OptionCode FROM Renewal.WorkflowOption WHERE TenantId=pt.TenantId AND OptionGroupCode=N'OutreachStatus' AND IsDefault=1 AND IsActive=1 AND IsDeleted=0 ORDER BY SortOrder,OptionCode) outreach
CROSS APPLY (SELECT TOP (1) OptionCode FROM Renewal.WorkflowOption WHERE TenantId=pt.TenantId AND OptionGroupCode=N'Sentiment' AND IsDefault=1 AND IsActive=1 AND IsDeleted=0 ORDER BY SortOrder,OptionCode) sentiment
OUTER APPLY (SELECT TOP 1 LineOfBusinessCode, LineOfBusinessName FROM Policy.PolicyLine WHERE TenantId=bp.TenantId AND PolicyId=bp.PolicyId AND IsDeleted=0 ORDER BY SortOrder) pl
OUTER APPLY (SELECT TOP 1 ProducerId, ProducerName, CsrId, CsrName FROM Policy.PolicyAssignment WHERE TenantId=bp.TenantId AND PolicyId=bp.PolicyId AND IsDeleted=0 ORDER BY CreatedDateUtc DESC, PolicyAssignmentId) pa
LEFT JOIN IAM.[User] u ON u.TenantId=bp.TenantId AND u.UserId = pa.ProducerId AND u.IsDeleted = 0
LEFT JOIN IAM.[User] csr ON csr.TenantId=bp.TenantId AND csr.UserId=pa.CsrId AND csr.IsDeleted=0
WHERE pt.IsDeleted = 0
  AND COALESCE(pt.AnnualizedPremium, pt.WrittenPremium, bp.AnnualPremium) IS NOT NULL
  AND (@TenantId IS NULL OR pt.TenantId = @TenantId)
  AND pt.ExpirationDate >= business.Today
  AND pt.ExpirationDate <= DATEADD(day, setting.InitiationLeadDays, business.Today)
  AND NOT EXISTS (SELECT 1 FROM Policy.PolicyTerm newer WHERE newer.TenantId=pt.TenantId AND newer.PolicyId=pt.PolicyId AND newer.TermNumber>pt.TermNumber AND newer.IsDeleted=0)
  AND NOT EXISTS (SELECT 1 FROM Renewal.RetentionCase existing WHERE existing.TenantId=pt.TenantId AND existing.SourcePolicyTermId=pt.PolicyTermId AND existing.IsDeleted=0)
ORDER BY pt.ExpirationDate;

SELECT @Eligible = COUNT(1) FROM @Candidates;

INSERT INTO Renewal.RetentionCase
    (RetentionCaseId, TenantId, PolicyId, SourcePolicyTermId, AccountId, AccountName, PolicyNumber, LineOfBusiness, Carrier, Producer, Csr,
     ExpirationDate, CurrentPremium, Stage, Priority, OutreachStatus, Sentiment, NextBestAction,
     NextActionDueDate, AssignedToUserId, AssignedToName, IsEscalated, IsAtRisk, IsSaved, InitiationSourceCode, InitiatedDateUtc,
     CreatedDateUtc, CreatedByUserId, IsDeleted)
SELECT NEWID(), c.TenantId, c.PolicyId, c.PolicyTermId, c.AccountId, c.AccountName, c.PolicyNumber, c.LineOfBusiness, c.CarrierName,
       COALESCE(c.AssignedToName,N''), COALESCE(c.CsrName,N''), c.ExpirationDate, c.CurrentPremium, c.StageCode, c.PriorityCode, c.OutreachCode, c.SentimentCode,
       N'Review renewal exposure and confirm incumbent or remarketing strategy.', DATEADD(day, 7, business.Today), c.AssignedToUserId, c.AssignedToName,
       0, 0, 0, @InitiationSourceCode, @Now, @Now, @InitiatedByUserId, 0
FROM @Candidates c
JOIN OPENJSON(@BusinessDatesJson) WITH(TenantId UNIQUEIDENTIFIER,Today DATE) business ON business.TenantId=c.TenantId
WHERE NOT EXISTS (SELECT 1 FROM Renewal.RetentionCase existing WITH (UPDLOCK, HOLDLOCK) WHERE existing.TenantId=c.TenantId AND existing.SourcePolicyTermId=c.PolicyTermId AND existing.IsDeleted=0);

SET @Created = @@ROWCOUNT;
COMMIT TRANSACTION;
SELECT @Eligible AS EligiblePolicyTerms, @Created AS CreatedCases;";

        return await cn.QuerySingleAsync<RenewalInitiationResultDto>(new CommandDefinition(sql, new { request.TenantId, request.MaxCases, request.InitiationSourceCode, request.InitiatedByUserId, NowUtc = now, BusinessDatesJson = JsonSerializer.Serialize(businessDates) }, cancellationToken: cancellationToken));
    }

    private sealed class BusinessTimeZone
    {
        public Guid TenantId { get; set; }
        public string? TimeZoneId { get; set; }
    }

    public async Task LaunchPlacementAsync(Guid retentionCaseId, LaunchRenewalPlacementRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;

DECLARE @OpportunityId UNIQUEIDENTIFIER;
DECLARE @SubmissionId UNIQUEIDENTIFIER;
DECLARE @AccountId UNIQUEIDENTIFIER;
DECLARE @AccountName NVARCHAR(200);
DECLARE @LineOfBusiness NVARCHAR(100);
DECLARE @CurrentPremium DECIMAL(18,2);
DECLARE @ExpirationDate DATE;
DECLARE @AssignedToUserId UNIQUEIDENTIFIER;
DECLARE @StageId UNIQUEIDENTIFIER;
DECLARE @StageName NVARCHAR(50);
DECLARE @OpportunityNumber NVARCHAR(50);
DECLARE @SubmissionNumber NVARCHAR(50);

SELECT @OpportunityId = RenewalOpportunityId, @SubmissionId = RenewalSubmissionId, @AccountId = AccountId,
       @AccountName = AccountName, @LineOfBusiness = LineOfBusiness, @CurrentPremium = CurrentPremium,
       @ExpirationDate = ExpirationDate, @AssignedToUserId = AssignedToUserId
FROM Renewal.RetentionCase WITH (UPDLOCK, HOLDLOCK)
WHERE RetentionCaseId = @RetentionCaseId AND TenantId = @TenantId AND IsDeleted = 0;

IF @AccountId IS NULL THROW 53001, 'Renewal retention case was not found or has no account.', 1;
IF NOT EXISTS (SELECT 1 FROM Client.Account WITH (UPDLOCK,HOLDLOCK) WHERE AccountId=@AccountId AND TenantId=@TenantId AND IsDeleted=0)
    THROW 53003, 'Renewal account is not active in this tenant.', 1;
IF @OpportunityId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM CRM.Opportunity WHERE OpportunityId=@OpportunityId AND AccountId=@AccountId AND TenantId=@TenantId AND IsDeleted=0)
    THROW 53004, 'Linked renewal opportunity does not match the account and tenant.', 1;
IF @SubmissionId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM Submissions.Submission WHERE SubmissionId=@SubmissionId AND AccountId=@AccountId AND OpportunityId=@OpportunityId AND TenantId=@TenantId AND IsDeleted=0)
    THROW 53005, 'Linked renewal submission does not match the opportunity, account and tenant.', 1;

IF @OpportunityId IS NULL
BEGIN
    SELECT TOP 1 @StageId=OpportunityStageId, @StageName=StageName
    FROM CRM.OpportunityStage
    WHERE TenantId=@TenantId AND IsActive=1
    ORDER BY CASE WHEN StageCode IN (N'QUALIFICATION',N'DISCOVERY') OR StageName IN (N'Qualification',N'Discovery') THEN 0 ELSE 1 END, SortOrder;
    IF @StageId IS NULL THROW 53002, 'No active opportunity stage is configured for this tenant.', 1;

    DECLARE @NextOpportunityNumber INT = ISNULL((SELECT COUNT(1) FROM CRM.Opportunity WITH (UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND IsDeleted=0),0)+1;
    SET @OpportunityNumber=CONCAT(N'OPP-',FORMAT(SYSUTCDATETIME(),N'yyyyMMdd'),N'-',FORMAT(@NextOpportunityNumber,N'00000'));
    WHILE EXISTS(SELECT 1 FROM CRM.Opportunity WHERE TenantId=@TenantId AND OpportunityNumber=@OpportunityNumber AND IsDeleted=0)
    BEGIN SET @NextOpportunityNumber+=1; SET @OpportunityNumber=CONCAT(N'OPP-',FORMAT(SYSUTCDATETIME(),N'yyyyMMdd'),N'-',FORMAT(@NextOpportunityNumber,N'00000')); END;

    SET @OpportunityId=NEWID();
    INSERT INTO CRM.Opportunity
        (OpportunityId,TenantId,OpportunityNumber,AccountId,OpportunityName,EstimatedAmount,OwnerUserId,CloseDate,WinProbability,ForecastCategoryCode,StageName,OpportunityStageId,StatusCodeId,Description,CreatedDateUtc,CreatedByUserId,IsDeleted)
    VALUES
        (@OpportunityId,@TenantId,@OpportunityNumber,@AccountId,CONCAT(@AccountName,N' - ',@LineOfBusiness,N' Renewal'),@CurrentPremium,@AssignedToUserId,@ExpirationDate,75,N'Pipeline',@StageName,@StageId,1,N'Automatically created from an expiring policy term.',SYSUTCDATETIME(),@LaunchedByUserId,0);

    INSERT INTO CRM.OpportunityLine
        (OpportunityLineId,TenantId,OpportunityId,LineOfBusiness,EstPremium,Priority,Status,IsPrimary,CreatedDateUtc,CreatedByUserId,IsDeleted)
    VALUES
        (NEWID(),@TenantId,@OpportunityId,@LineOfBusiness,@CurrentPremium,N'Medium',N'Draft',1,SYSUTCDATETIME(),@LaunchedByUserId,0);

    INSERT INTO CRM.OpportunityWorkflowEvent
        (WorkflowEventId,TenantId,OpportunityId,EventType,EventTitle,EventDetail,RelatedEntityName,RelatedEntityId,EventDateUtc,CreatedDateUtc,CreatedByUserId,IsDeleted)
    VALUES
        (NEWID(),@TenantId,@OpportunityId,N'Renewal',N'Renewal opportunity created',N'Opportunity created from an expiring policy term.',N'RenewalRetentionCase',@RetentionCaseId,SYSUTCDATETIME(),SYSUTCDATETIME(),@LaunchedByUserId,0);
END;

IF @SubmissionId IS NULL
BEGIN
    SET @SubmissionId=NEWID();
    SET @SubmissionNumber=N'SUB-'+CONVERT(NVARCHAR(8),SYSUTCDATETIME(),112)+N'-'+RIGHT(N'0000'+CAST(NEXT VALUE FOR Submissions.SubmissionSeq AS NVARCHAR(20)),4);
    INSERT INTO Submissions.Submission
        (SubmissionId,TenantId,AccountId,OpportunityId,SubmissionNumber,LineOfBusiness,Status,Priority,AssignedToUserId,EffectiveDate,ExpirationDate,TargetPremium,MarketCount,QuoteCount,CreatedDateUtc,CreatedByUserId,IsDeleted)
    VALUES
        (@SubmissionId,@TenantId,@AccountId,@OpportunityId,@SubmissionNumber,@LineOfBusiness,N'Draft',N'Normal',@AssignedToUserId,@ExpirationDate,DATEADD(year,1,@ExpirationDate),@CurrentPremium,0,0,SYSUTCDATETIME(),@LaunchedByUserId,0);

    INSERT INTO CRM.OpportunitySubmission
        (SubmissionId,TenantId,OpportunityId,SubmissionNumber,LineOfBusiness,Status,TargetPremium,CreatedDateUtc,CreatedByUserId,IsDeleted)
    SELECT @SubmissionId,@TenantId,@OpportunityId,@SubmissionNumber,@LineOfBusiness,N'Draft',@CurrentPremium,SYSUTCDATETIME(),@LaunchedByUserId,0
    WHERE NOT EXISTS(SELECT 1 FROM CRM.OpportunitySubmission WHERE SubmissionId=@SubmissionId AND IsDeleted=0);
END;

UPDATE Renewal.RetentionCase
SET RenewalOpportunityId=@OpportunityId, RenewalSubmissionId=@SubmissionId, Stage=N'Remarket', NextBestAction=N'Complete underwriting updates and request renewal terms.',
    ModifiedDateUtc=SYSUTCDATETIME(), ModifiedByUserId=@LaunchedByUserId
WHERE RetentionCaseId=@RetentionCaseId AND TenantId=@TenantId AND IsDeleted=0;

INSERT INTO Renewal.RetentionActivity
    (RetentionActivityId,TenantId,RetentionCaseId,ActivityType,Subject,Outcome,Notes,ActivityDateUtc,CreatedByName,CreatedDateUtc,CreatedByUserId,IsDeleted)
SELECT NEWID(),@TenantId,@RetentionCaseId,N'Remarket',N'Renewal placement launched',N'Completed',CONCAT(N'Opportunity ',@OpportunityNumber,N' and submission ',@SubmissionNumber,N' are ready.'),SYSUTCDATETIME(),N'System',SYSUTCDATETIME(),@LaunchedByUserId,0
WHERE NOT EXISTS(SELECT 1 FROM Renewal.RetentionActivity WHERE RetentionCaseId=@RetentionCaseId AND Subject=N'Renewal placement launched' AND IsDeleted=0);

COMMIT TRANSACTION;";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { RetentionCaseId = retentionCaseId, request.TenantId, request.LaunchedByUserId }, cancellationToken: cancellationToken));
    }

    public async Task<RenewalRetentionDetailDto?> GetDetailAsync(Guid tenantId, Guid retentionCaseId, CancellationToken cancellationToken = default)
    {
        var sql = $@"
SELECT {CaseColumns}
FROM Renewal.RetentionCase
WHERE RetentionCaseId = @RetentionCaseId AND TenantId = @TenantId AND IsDeleted = 0;

SELECT RetentionActivityId, TenantId, RetentionCaseId, ActivityType, Subject, Outcome, Notes, ActivityDateUtc, CreatedByName
FROM Renewal.RetentionActivity
WHERE RetentionCaseId = @RetentionCaseId AND TenantId = @TenantId AND IsDeleted = 0
ORDER BY ActivityDateUtc DESC;

SELECT RetentionOfferId, TenantId, RetentionCaseId, OfferName, OfferType, PremiumImpact, RetentionLift, Status, PresentedDateUtc, AcceptedDateUtc, Notes
FROM Renewal.RetentionOffer
WHERE RetentionCaseId = @RetentionCaseId AND TenantId = @TenantId AND IsDeleted = 0
ORDER BY CreatedDateUtc DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql, new { TenantId = tenantId, RetentionCaseId = retentionCaseId }, cancellationToken: cancellationToken));
        var item = await multi.ReadSingleOrDefaultAsync<RenewalRetentionCaseDto>();
        if (item is null) return null;

        return new RenewalRetentionDetailDto
        {
            Case = item,
            Activities = (await multi.ReadAsync<RenewalRetentionActivityDto>()).AsList(),
            Offers = (await multi.ReadAsync<RenewalRetentionOfferDto>()).AsList()
        };
    }

    public async Task<Guid> CreateCaseAsync(CreateRenewalRetentionCaseRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
IF @PolicyId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM Submissions.BoundPolicy WHERE PolicyId=@PolicyId AND TenantId=@TenantId AND IsDeleted=0 AND (@AccountId IS NULL OR AccountId=@AccountId))
    THROW 53006, 'Renewal policy must match the tenant and supplied account.', 1;
IF @AccountId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM Client.Account WHERE AccountId=@AccountId AND TenantId=@TenantId AND IsDeleted=0)
    THROW 53007, 'Renewal account must be active in this tenant.', 1;
IF EXISTS (SELECT 1 FROM (VALUES (N'Stage',@Stage),(N'Priority',@Priority),(N'OutreachStatus',@OutreachStatus),(N'Sentiment',@Sentiment)) requested(GroupCode,ValueCode)
    WHERE NOT EXISTS (SELECT 1 FROM Renewal.WorkflowOption configured WHERE configured.TenantId=@TenantId AND configured.OptionGroupCode=requested.GroupCode AND (configured.OptionCode=requested.ValueCode OR configured.DisplayName=requested.ValueCode) AND configured.IsActive=1 AND configured.IsDeleted=0))
    THROW 53011, 'Renewal stage, priority, outreach and sentiment must be active tenant configuration values.', 1;
IF @Stage IN (N'Renewed',N'Saved') THROW 53008, 'A new renewal case cannot claim completed renewal.', 1;
INSERT INTO Renewal.RetentionCase
(RetentionCaseId, TenantId, PolicyId, AccountId, AccountName, PolicyNumber, LineOfBusiness, Carrier, Producer, Csr, ExpirationDate,
 CurrentPremium, ProposedPremium, RetentionProbability, RiskScore, Stage, Priority, OutreachStatus, Sentiment, RiskDrivers,
 NextBestAction, NextActionDueDate, AssignedToUserId, AssignedToName, IsEscalated, IsAtRisk, IsSaved, CreatedDateUtc, CreatedByUserId, IsDeleted)
VALUES
(@RetentionCaseId, @TenantId, @PolicyId, @AccountId, @AccountName, @PolicyNumber, @LineOfBusiness, @Carrier, @Producer, @Csr, @ExpirationDate,
 @CurrentPremium, @ProposedPremium, @RetentionProbability, @RiskScore, @Stage, @Priority, @OutreachStatus, @Sentiment, @RiskDrivers,
 @NextBestAction, @NextActionDueDate, @AssignedToUserId, @AssignedToName, @IsEscalated, @IsAtRisk, 0, SYSUTCDATETIME(), @CreatedByUserId, 0);";
        var id = Guid.NewGuid();
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            RetentionCaseId = id,
            request.TenantId,
            request.PolicyId,
            request.AccountId,
            request.AccountName,
            request.PolicyNumber,
            request.LineOfBusiness,
            request.Carrier,
            request.Producer,
            request.Csr,
            request.ExpirationDate,
            request.CurrentPremium,
            request.ProposedPremium,
            request.RetentionProbability,
            request.RiskScore,
            request.Stage,
            request.Priority,
            request.OutreachStatus,
            request.Sentiment,
            request.RiskDrivers,
            request.NextBestAction,
            request.NextActionDueDate,
            request.AssignedToUserId,
            request.AssignedToName,
            request.IsEscalated,
            request.IsAtRisk,
            request.CreatedByUserId
        }, cancellationToken: cancellationToken));
        return id;
    }

    public async Task UpdateStageAsync(Guid retentionCaseId, UpdateRenewalRetentionStageRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF NOT EXISTS (SELECT 1 FROM Renewal.RetentionCase WITH (UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND RetentionCaseId=@RetentionCaseId AND IsDeleted=0)
    THROW 53009, 'Renewal case was not found.', 1;
IF EXISTS (SELECT 1 FROM (VALUES (N'Stage',@Stage),(N'OutreachStatus',@OutreachStatus),(N'Sentiment',@Sentiment)) requested(GroupCode,ValueCode)
    WHERE NOT EXISTS (SELECT 1 FROM Renewal.WorkflowOption configured JOIN Renewal.RetentionCase rc ON rc.TenantId=configured.TenantId
        WHERE rc.RetentionCaseId=@RetentionCaseId AND configured.OptionGroupCode=requested.GroupCode AND (configured.OptionCode=requested.ValueCode OR configured.DisplayName=requested.ValueCode) AND configured.IsActive=1 AND configured.IsDeleted=0))
    THROW 53012, 'Renewal stage, outreach and sentiment must be active tenant configuration values.', 1;
IF (@IsSaved=1 OR @Stage IN (N'Saved',N'Renewed')) AND NOT EXISTS
(
    SELECT 1 FROM Renewal.RetentionCase rc
    JOIN Submissions.BoundPolicy result ON result.PolicyId=rc.ResultPolicyId AND result.TenantId=rc.TenantId AND result.IsDeleted=0
    JOIN Policy.PolicyTerm term ON term.PolicyTermId=rc.ResultPolicyTermId AND term.PolicyId=result.PolicyId AND term.TenantId=rc.TenantId AND term.IsDeleted=0
    WHERE rc.RetentionCaseId=@RetentionCaseId AND rc.IsDeleted=0 AND result.AccountId=rc.AccountId
      AND term.EffectiveDate>=rc.ExpirationDate
      AND (rc.PolicyId IS NULL OR result.PolicyId<>rc.PolicyId OR rc.SourcePolicyTermId IS NOT NULL AND term.PolicyTermId<>rc.SourcePolicyTermId)
)
    THROW 53010, 'Renewal completion requires a linked next policy and term for the same tenant and account.', 1;
UPDATE Renewal.RetentionCase
SET Stage = @Stage,
    OutreachStatus = @OutreachStatus,
    Sentiment = @Sentiment,
    NextBestAction = @NextBestAction,
    NextActionDueDate = @NextActionDueDate,
    IsEscalated = @IsEscalated,
    IsAtRisk = @IsAtRisk,
    IsSaved = @IsSaved,
    LastTouchDateUtc = SYSUTCDATETIME(),
    ModifiedDateUtc = SYSUTCDATETIME(),
    ModifiedByUserId = @ModifiedByUserId
WHERE RetentionCaseId = @RetentionCaseId AND TenantId = @TenantId AND IsDeleted = 0;
COMMIT TRANSACTION;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            RetentionCaseId = retentionCaseId,
            request.TenantId,
            request.Stage,
            request.OutreachStatus,
            request.Sentiment,
            request.NextBestAction,
            request.NextActionDueDate,
            request.IsEscalated,
            request.IsAtRisk,
            request.IsSaved,
            request.ModifiedByUserId
        }, cancellationToken: cancellationToken));
    }

    public async Task<Guid> AddActivityAsync(CreateRenewalRetentionActivityRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF NOT EXISTS (SELECT 1 FROM Renewal.RetentionCase WITH (UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND RetentionCaseId=@RetentionCaseId AND IsDeleted=0)
    THROW 53013, 'Active renewal case was not found.', 1;
IF NOT EXISTS (SELECT 1 FROM Renewal.WorkflowOption WHERE TenantId=@TenantId AND OptionGroupCode=N'ActivityType' AND (OptionCode=@ActivityType OR DisplayName=@ActivityType) AND IsActive=1 AND IsDeleted=0)
    THROW 53014, 'Renewal activity type must be active tenant configuration.', 1;
IF NOT EXISTS (SELECT 1 FROM Renewal.WorkflowOption WHERE TenantId=@TenantId AND OptionGroupCode=N'ActivityOutcome' AND (OptionCode=@Outcome OR DisplayName=@Outcome) AND IsActive=1 AND IsDeleted=0)
    THROW 53017, 'Renewal activity outcome must be active tenant configuration.', 1;
INSERT INTO Renewal.RetentionActivity
(RetentionActivityId, TenantId, RetentionCaseId, ActivityType, Subject, Outcome, Notes, ActivityDateUtc, CreatedByName, CreatedDateUtc, CreatedByUserId, IsDeleted)
VALUES
(@RetentionActivityId, @TenantId, @RetentionCaseId, @ActivityType, @Subject, @Outcome, @Notes, @ActivityDateUtc, @CreatedByName, SYSUTCDATETIME(), @CreatedByUserId, 0);
UPDATE Renewal.RetentionCase
SET LastTouchDateUtc = CASE WHEN LastTouchDateUtc IS NULL OR LastTouchDateUtc < @ActivityDateUtc THEN @ActivityDateUtc ELSE LastTouchDateUtc END,
    ModifiedDateUtc = SYSUTCDATETIME(),
    ModifiedByUserId = @CreatedByUserId
WHERE RetentionCaseId = @RetentionCaseId AND TenantId = @TenantId AND IsDeleted = 0;
COMMIT TRANSACTION;";
        var id = Guid.NewGuid();
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            RetentionActivityId = id,
            request.TenantId,
            request.RetentionCaseId,
            request.ActivityType,
            request.Subject,
            request.Outcome,
            request.Notes,
            request.ActivityDateUtc,
            request.CreatedByName,
            request.CreatedByUserId
        }, cancellationToken: cancellationToken));
        return id;
    }

    public async Task<Guid> AddOfferAsync(CreateRenewalRetentionOfferRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF NOT EXISTS (SELECT 1 FROM Renewal.RetentionCase WITH (UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND RetentionCaseId=@RetentionCaseId AND IsDeleted=0)
    THROW 53013, 'Active renewal case was not found.', 1;
IF EXISTS (SELECT 1 FROM (VALUES (N'OfferType',@OfferType),(N'OfferStatus',@Status)) v(GroupCode,ValueCode)
    WHERE NOT EXISTS (SELECT 1 FROM Renewal.WorkflowOption o WHERE o.TenantId=@TenantId AND o.OptionGroupCode=v.GroupCode AND (o.OptionCode=v.ValueCode OR o.DisplayName=v.ValueCode) AND o.IsActive=1 AND o.IsDeleted=0))
    THROW 53015, 'Renewal offer type and status must be active tenant configuration.', 1;
INSERT INTO Renewal.RetentionOffer
(RetentionOfferId, TenantId, RetentionCaseId, OfferName, OfferType, PremiumImpact, RetentionLift, Status, PresentedDateUtc, AcceptedDateUtc, Notes, CreatedDateUtc, CreatedByUserId, IsDeleted)
VALUES
(@RetentionOfferId, @TenantId, @RetentionCaseId, @OfferName, @OfferType, @PremiumImpact, @RetentionLift, @Status,
 CASE WHEN @Status IN (N'Presented', N'Accepted') THEN SYSUTCDATETIME() ELSE NULL END,
 CASE WHEN @Status = N'Accepted' THEN SYSUTCDATETIME() ELSE NULL END,
 @Notes, SYSUTCDATETIME(), @CreatedByUserId, 0);
COMMIT TRANSACTION;";
        var id = Guid.NewGuid();
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            RetentionOfferId = id,
            request.TenantId,
            request.RetentionCaseId,
            request.OfferName,
            request.OfferType,
            request.PremiumImpact,
            request.RetentionLift,
            request.Status,
            request.Notes,
            request.CreatedByUserId
        }, cancellationToken: cancellationToken));
        return id;
    }

    public async Task UpdateOfferStatusAsync(Guid retentionOfferId, UpdateRenewalRetentionOfferStatusRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF NOT EXISTS (SELECT 1 FROM Renewal.WorkflowOption WHERE TenantId=@TenantId AND OptionGroupCode=N'OfferStatus' AND (OptionCode=@Status OR DisplayName=@Status) AND IsActive=1 AND IsDeleted=0)
    THROW 53015, 'Renewal offer status must be active tenant configuration.', 1;
UPDATE Renewal.RetentionOffer
SET Status = @Status,
    PresentedDateUtc = CASE WHEN @Status IN (N'Presented', N'Accepted') AND PresentedDateUtc IS NULL THEN SYSUTCDATETIME() ELSE PresentedDateUtc END,
    AcceptedDateUtc = CASE WHEN @Status = N'Accepted' THEN COALESCE(AcceptedDateUtc,SYSUTCDATETIME()) ELSE AcceptedDateUtc END,
    ModifiedDateUtc = SYSUTCDATETIME(),
    ModifiedByUserId = @ModifiedByUserId
WHERE RetentionOfferId = @RetentionOfferId AND TenantId = @TenantId AND IsDeleted = 0
  AND EXISTS (SELECT 1 FROM Renewal.RetentionCase rc WHERE rc.RetentionCaseId=RetentionOffer.RetentionCaseId AND rc.TenantId=@TenantId AND rc.IsDeleted=0);
IF @@ROWCOUNT <> 1 THROW 53016, 'Active renewal offer was not found.', 1;

UPDATE rc
SET ModifiedDateUtc = SYSUTCDATETIME(),
    ModifiedByUserId = @ModifiedByUserId
FROM Renewal.RetentionCase rc
INNER JOIN Renewal.RetentionOffer ro ON ro.RetentionCaseId = rc.RetentionCaseId AND ro.TenantId=rc.TenantId
WHERE ro.RetentionOfferId = @RetentionOfferId AND rc.TenantId=@TenantId AND rc.IsDeleted = 0;
COMMIT TRANSACTION;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { RetentionOfferId = retentionOfferId, request.TenantId, request.Status, request.ModifiedByUserId }, cancellationToken: cancellationToken));
    }
}
