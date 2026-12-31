using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.PolicyCancellations;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class PolicyCancellationRepository : IPolicyCancellationRepository
{
    private const string CancellationColumns = @"CancellationId, TenantId, PolicyId, PolicyTransactionId, AccountId, CancellationNumber, PolicyNumber, AccountName, LineOfBusiness,
        Carrier, CancellationReason, CancellationType, RequestType, RequestDateUtc, EffectiveDate, CancellationDate, ReinstatementDate,
        ReturnPremium, PremiumDue, Status, Priority, RequestedByName, AssignedToName, ApprovedByName, ReinstatedByName, Notes,
        WorkflowStage, DueDate, ApprovedDateUtc, IsUrgent, IsArchived";

    private readonly ISqlConnectionFactory _connectionFactory;

    public PolicyCancellationRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    public async Task<PolicyCancellationCenterDto> GetCenterAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SELECT CancellationId, TenantId, PolicyId, PolicyTransactionId, AccountId, CancellationNumber, PolicyNumber, AccountName, LineOfBusiness,
       Carrier, CancellationReason, CancellationType, RequestType, RequestDateUtc, EffectiveDate, CancellationDate, ReinstatementDate,
       ReturnPremium, PremiumDue, Status, Priority, RequestedByName, AssignedToName, ApprovedByName, ReinstatedByName, Notes,
       WorkflowStage, DueDate, ApprovedDateUtc, IsUrgent, IsArchived
FROM Policy.PolicyCancellation
WHERE TenantId = @TenantId AND IsDeleted = 0 AND IsArchived = 0
ORDER BY IsUrgent DESC, DueDate, RequestDateUtc DESC;

SELECT ActivityId, CancellationId, TenantId, ActivityType, Subject, Notes, CreatedByName, ActivityDateUtc
FROM Policy.PolicyCancellationActivity
WHERE TenantId = @TenantId AND IsDeleted = 0
  AND EXISTS (SELECT 1 FROM Policy.PolicyCancellation pc WHERE pc.CancellationId=PolicyCancellationActivity.CancellationId AND pc.TenantId=@TenantId AND pc.IsDeleted=0 AND pc.IsArchived=0)
ORDER BY ActivityDateUtc DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: cancellationToken));
        return new PolicyCancellationCenterDto
        {
            Cancellations = (await multi.ReadAsync<PolicyCancellationDto>()).AsList(),
            Activities = (await multi.ReadAsync<PolicyCancellationActivityDto>()).AsList()
        };
    }

    public async Task<PolicyCancellationDetailDto?> GetDetailAsync(Guid cancellationId, CancellationToken cancellationToken = default)
    {
        var sql = $@"
SELECT {CancellationColumns}
FROM Policy.PolicyCancellation
WHERE CancellationId = @CancellationId AND IsDeleted = 0;

SELECT ActivityId, CancellationId, TenantId, ActivityType, Subject, Notes, CreatedByName, ActivityDateUtc
FROM Policy.PolicyCancellationActivity
WHERE CancellationId = @CancellationId AND IsDeleted = 0
  AND TenantId=(SELECT TenantId FROM Policy.PolicyCancellation WHERE CancellationId=@CancellationId AND IsDeleted=0)
ORDER BY ActivityDateUtc DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql, new { CancellationId = cancellationId }, cancellationToken: cancellationToken));
        var cancellation = await multi.ReadSingleOrDefaultAsync<PolicyCancellationDto>();
        if (cancellation is null) return null;

        return new PolicyCancellationDetailDto
        {
            Cancellation = cancellation,
            Activities = (await multi.ReadAsync<PolicyCancellationActivityDto>()).AsList()
        };
    }

    public async Task<Guid> CreateAsync(CreatePolicyCancellationRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
SELECT @PolicyNumber=p.PolicyNumber, @AccountName=a.AccountName, @LineOfBusiness=p.LineOfBusiness, @Carrier=COALESCE(NULLIF(ac.CarrierName,N''),c.CarrierName)
FROM Submissions.BoundPolicy p WITH (UPDLOCK,HOLDLOCK)
JOIN Client.Account a ON a.TenantId=p.TenantId AND a.AccountId=p.AccountId AND a.IsDeleted=0
LEFT JOIN Agency.Carrier ac ON ac.TenantId=p.TenantId AND ac.CarrierId=p.CarrierId AND ac.IsDeleted=0
LEFT JOIN Core.Carrier c ON c.TenantId=p.TenantId AND c.CarrierId=p.CarrierId AND c.IsDeleted=0
WHERE p.TenantId=@TenantId AND p.PolicyId=@PolicyId AND p.AccountId=@AccountId AND p.IsDeleted=0;
IF @@ROWCOUNT<>1 OR NULLIF(@Carrier,N'') IS NULL THROW 51000, 'Select a linked policy with an account and carrier.', 1;
IF NOT EXISTS (SELECT 1 FROM Policy.CancellationReason WHERE TenantId=@TenantId AND ReasonName=@CancellationReason AND IsActive=1 AND IsDeleted=0)
    THROW 51000, 'Select a configured cancellation reason.', 1;
IF EXISTS (SELECT 1 FROM (VALUES(N'CancellationType',@CancellationType),(N'CancellationPriority',@Priority),(N'CancellationRequestType',@RequestType)) v(GroupCode,Code)
    WHERE NOT EXISTS (SELECT 1 FROM Policy.PolicyLifecycleOption o WHERE o.TenantId=@TenantId AND o.OptionGroupCode=v.GroupCode AND o.OptionCode=v.Code AND o.IsActive=1 AND o.IsDeleted=0))
    THROW 51000, 'Select configured cancellation workflow values.', 1;
DECLARE @NextNumber INT = (SELECT COUNT(1) + 1 FROM Policy.PolicyCancellation WITH (UPDLOCK,HOLDLOCK) WHERE TenantId = @TenantId);
DECLARE @CancellationNumber NVARCHAR(50) = CONCAT(CASE WHEN @RequestType = N'Reinstatement' THEN N'REI-' ELSE N'CAN-' END, FORMAT(SYSUTCDATETIME(), N'yyyy'), N'-', FORMAT(@NextNumber, N'0000'));
DECLARE @Status NVARCHAR(40) = CASE WHEN @RequestType = N'Reinstatement' THEN N'Reinstatement Pending' ELSE N'Pending' END;
DECLARE @WorkflowStage NVARCHAR(80) = CASE WHEN @RequestType = N'Reinstatement' THEN N'Reinstatement Review' ELSE N'Cancellation Intake' END;

INSERT INTO Policy.PolicyCancellation
(CancellationId, TenantId, PolicyId, AccountId, CancellationNumber, PolicyNumber, AccountName, LineOfBusiness, Carrier, CancellationReason,
 CancellationType, RequestType, RequestDateUtc, EffectiveDate, CancellationDate, ReinstatementDate, ReturnPremium, PremiumDue, Status, Priority,
 RequestedByName, AssignedToName, Notes, WorkflowStage, DueDate, IsUrgent, IsArchived, CreatedDateUtc, CreatedByUserId, IsDeleted)
VALUES
(@CancellationId, @TenantId, @PolicyId, @AccountId, @CancellationNumber, @PolicyNumber, @AccountName, @LineOfBusiness, @Carrier, @CancellationReason,
 @CancellationType, @RequestType, SYSUTCDATETIME(), @EffectiveDate,
 NULL,
 NULL,
 @ReturnPremium, @PremiumDue, @Status, @Priority, @RequestedByName, @AssignedToName, @Notes, @WorkflowStage, @DueDate, @IsUrgent, 0, SYSUTCDATETIME(), @CreatedByUserId, 0);

INSERT INTO Policy.PolicyCancellationActivity
(ActivityId, CancellationId, TenantId, ActivityType, Subject, Notes, CreatedByName, ActivityDateUtc, CreatedDateUtc, CreatedByUserId, IsDeleted)
VALUES
(NEWID(), @CancellationId, @TenantId, N'Created', CONCAT(@RequestType, N' request created'), @Notes, @RequestedByName, SYSUTCDATETIME(), SYSUTCDATETIME(), @CreatedByUserId, 0);
COMMIT TRANSACTION;";
        var id = Guid.NewGuid();
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            CancellationId = id,
            request.TenantId,
            request.PolicyId,
            request.AccountId,
            request.PolicyNumber,
            request.AccountName,
            request.LineOfBusiness,
            request.Carrier,
            request.CancellationReason,
            request.CancellationType,
            request.RequestType,
            request.EffectiveDate,
            request.ReturnPremium,
            request.PremiumDue,
            request.Priority,
            request.RequestedByName,
            request.AssignedToName,
            request.Notes,
            request.DueDate,
            request.IsUrgent,
            request.CreatedByUserId
        }, cancellationToken: cancellationToken));
        return id;
    }

    public async Task UpdateAsync(Guid cancellationId, UpdatePolicyCancellationRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
UPDATE Policy.PolicyCancellation
SET CancellationReason = @CancellationReason,
    CancellationType = @CancellationType,
    EffectiveDate = @EffectiveDate,
    ReturnPremium = @ReturnPremium,
    PremiumDue = @PremiumDue,
    Priority = @Priority,
    AssignedToName = @AssignedToName,
    Notes = @Notes,
    DueDate = @DueDate,
    IsUrgent = @IsUrgent,
    ModifiedDateUtc = SYSUTCDATETIME(),
    ModifiedByUserId = @ModifiedByUserId
WHERE CancellationId = @CancellationId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            CancellationId = cancellationId,
            request.CancellationReason,
            request.CancellationType,
            request.EffectiveDate,
            request.ReturnPremium,
            request.PremiumDue,
            request.Priority,
            request.AssignedToName,
            request.Notes,
            request.DueDate,
            request.IsUrgent,
            request.ModifiedByUserId
        }, cancellationToken: cancellationToken));
    }

    public async Task UpdateStatusAsync(Guid cancellationId, UpdatePolicyCancellationStatusRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @TenantId UNIQUEIDENTIFIER = (SELECT TenantId FROM Policy.PolicyCancellation WHERE CancellationId = @CancellationId AND IsDeleted = 0);
IF @TenantId IS NULL THROW 52360, 'Cancellation request was not found.', 1;
IF @Status IN (N'Cancelled', N'Reinstated') AND NOT EXISTS
    (SELECT 1 FROM Policy.PolicyCancellation cancellation WITH (UPDLOCK, HOLDLOCK)
     JOIN Policy.PolicyTransaction transactionRecord ON transactionRecord.PolicyTransactionId = cancellation.PolicyTransactionId
       AND transactionRecord.TenantId = cancellation.TenantId AND transactionRecord.PolicyId = cancellation.PolicyId
       AND transactionRecord.TransactionTypeCode = cancellation.RequestType AND transactionRecord.IsDeleted = 0
     WHERE cancellation.CancellationId = @CancellationId AND cancellation.IsDeleted = 0
       AND transactionRecord.TransactionStatusCode IN (N'Issued', N'Completed'))
    THROW 52360, 'Complete the linked policy lifecycle transaction with carrier evidence before marking cancellation or reinstatement complete.', 1;

UPDATE Policy.PolicyCancellation
SET Status = @Status,
    WorkflowStage = CASE @Status
        WHEN N'Pending' THEN N'Cancellation Intake'
        WHEN N'Under Review' THEN N'Carrier / Service Review'
        WHEN N'Approved' THEN N'Approved Pending Cancellation'
        WHEN N'Cancelled' THEN N'Cancelled Policy'
        WHEN N'Denied' THEN N'Closed Denied'
        WHEN N'Rescinded' THEN N'Rescinded by Client'
        WHEN N'Reinstatement Pending' THEN N'Reinstatement Review'
        WHEN N'Reinstated' THEN N'Policy Reinstated'
        ELSE WorkflowStage
    END,
    ApprovedByName = CASE WHEN @Status IN (N'Approved', N'Cancelled', N'Reinstated') THEN @CreatedByName ELSE ApprovedByName END,
    ReinstatedByName = CASE WHEN @Status = N'Reinstated' THEN @CreatedByName ELSE ReinstatedByName END,
    ApprovedDateUtc = CASE WHEN @Status IN (N'Approved', N'Cancelled', N'Reinstated') THEN SYSUTCDATETIME() ELSE ApprovedDateUtc END,
    CancellationDate = CASE WHEN @Status = N'Cancelled' THEN EffectiveDate ELSE CancellationDate END,
    ReinstatementDate = CASE WHEN @Status = N'Reinstated' THEN COALESCE(ReinstatementDate, SYSUTCDATETIME()) ELSE ReinstatementDate END,
    ModifiedDateUtc = SYSUTCDATETIME(),
    ModifiedByUserId = @ModifiedByUserId
WHERE CancellationId = @CancellationId AND IsDeleted = 0;

INSERT INTO Policy.PolicyCancellationActivity
(ActivityId, CancellationId, TenantId, ActivityType, Subject, Notes, CreatedByName, ActivityDateUtc, CreatedDateUtc, CreatedByUserId, IsDeleted)
VALUES
(NEWID(), @CancellationId, @TenantId, N'Status', CONCAT(N'Status changed to ', @Status), @Notes, @CreatedByName, SYSUTCDATETIME(), SYSUTCDATETIME(), @ModifiedByUserId, 0);
COMMIT TRANSACTION;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            CancellationId = cancellationId,
            request.Status,
            request.Notes,
            request.CreatedByName,
            request.ModifiedByUserId
        }, cancellationToken: cancellationToken));
    }

    public async Task<Guid> AddActivityAsync(AddPolicyCancellationActivityRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
DECLARE @TenantId UNIQUEIDENTIFIER = (SELECT TenantId FROM Policy.PolicyCancellation WHERE CancellationId = @CancellationId AND IsDeleted = 0);
INSERT INTO Policy.PolicyCancellationActivity
(ActivityId, CancellationId, TenantId, ActivityType, Subject, Notes, CreatedByName, ActivityDateUtc, CreatedDateUtc, CreatedByUserId, IsDeleted)
VALUES
(@ActivityId, @CancellationId, @TenantId, @ActivityType, @Subject, @Notes, @CreatedByName, SYSUTCDATETIME(), SYSUTCDATETIME(), @CreatedByUserId, 0);
UPDATE Policy.PolicyCancellation
SET ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @CreatedByUserId
WHERE CancellationId = @CancellationId AND IsDeleted = 0;";
        var id = Guid.NewGuid();
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            ActivityId = id,
            request.CancellationId,
            request.ActivityType,
            request.Subject,
            request.Notes,
            request.CreatedByName,
            request.CreatedByUserId
        }, cancellationToken: cancellationToken));
        return id;
    }

    public async Task ArchiveAsync(Guid cancellationId, Guid? modifiedByUserId, CancellationToken cancellationToken = default)
    {
        const string sql = @"
UPDATE Policy.PolicyCancellation
SET IsArchived = 1,
    ModifiedDateUtc = SYSUTCDATETIME(),
    ModifiedByUserId = @ModifiedByUserId
WHERE CancellationId = @CancellationId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { CancellationId = cancellationId, ModifiedByUserId = modifiedByUserId }, cancellationToken: cancellationToken));
    }
}
