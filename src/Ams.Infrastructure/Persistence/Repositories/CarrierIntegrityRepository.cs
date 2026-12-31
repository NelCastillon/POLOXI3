using System.Data;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.Carriers;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class CarrierIntegrityRepository(ISqlConnectionFactory factory) : ICarrierIntegrityRepository
{
    internal const string Access = "DECLARE @accessCode nvarchar(120)='CARRIER_CONFIG_MANAGE';\n" + TenantAccess;
    internal const string TenantAccess = """
        DECLARE @now datetime2=SYSUTCDATETIME();
        IF NOT EXISTS(SELECT 1 FROM IAM.[User] u JOIN Core.Tenant t ON t.TenantId=u.TenantId
            WHERE u.UserId=@actor AND u.TenantId=@tenant AND u.IsActive=1 AND u.IsDeleted=0 AND t.IsActive=1 AND t.IsDeleted=0)
            THROW 53501,'Inactive user or tenant.',1;
        DECLARE @roles TABLE(RoleId uniqueidentifier,RoleCode nvarchar(256));
        INSERT @roles SELECT r.RoleId,r.RoleCode FROM IAM.UserRole ur JOIN IAM.Role r ON r.RoleId=ur.RoleId AND r.TenantId=ur.TenantId
        WHERE ur.TenantId=@tenant AND ur.UserId=@actor AND ur.IsActive=1 AND ur.IsDeleted=0 AND r.IsActive=1 AND r.IsDeleted=0
          AND (ur.EffectiveStartDateUtc IS NULL OR ur.EffectiveStartDateUtc<=@now) AND (ur.EffectiveEndDateUtc IS NULL OR ur.EffectiveEndDateUtc>@now)
          AND (ur.ScopeTypeCode IS NULL OR (ur.ScopeTypeCode='Tenant' AND (ur.ScopeValue IS NULL OR TRY_CONVERT(uniqueidentifier,ur.ScopeValue)=@tenant)));
        IF NOT EXISTS(SELECT 1 FROM @roles WHERE RoleCode='TENANT_ADMIN') AND NOT EXISTS(
            SELECT 1 FROM IAM.Permission p WHERE p.TenantId=@tenant AND p.PermissionCode=@accessCode AND p.IsActive=1 AND p.IsDeleted=0
            AND NOT EXISTS(SELECT 1 FROM IAM.UserPermissionOverride o WHERE o.PermissionId=p.PermissionId AND o.UserId=@actor AND o.IsAllowed=0 AND (o.EffectiveStartDateUtc IS NULL OR o.EffectiveStartDateUtc<=@now) AND (o.EffectiveEndDateUtc IS NULL OR o.EffectiveEndDateUtc>@now))
            AND NOT EXISTS(SELECT 1 FROM IAM.UserPermission up WHERE up.TenantId=@tenant AND up.PermissionId=p.PermissionId AND up.UserId=@actor AND up.IsDeleted=0 AND up.IsGranted=0 AND (up.EffectiveStartDateUtc IS NULL OR up.EffectiveStartDateUtc<=@now) AND (up.ExpiresDateUtc IS NULL OR up.ExpiresDateUtc>@now))
            AND (EXISTS(SELECT 1 FROM IAM.RolePermission rp JOIN @roles r ON r.RoleId=rp.RoleId WHERE rp.TenantId=@tenant AND rp.PermissionId=p.PermissionId AND rp.IsAllowed=1 AND rp.IsDeleted=0)
              OR EXISTS(SELECT 1 FROM IAM.UserPermission up WHERE up.TenantId=@tenant AND up.PermissionId=p.PermissionId AND up.UserId=@actor AND up.IsDeleted=0 AND up.IsGranted=1 AND (up.EffectiveStartDateUtc IS NULL OR up.EffectiveStartDateUtc<=@now) AND (up.ExpiresDateUtc IS NULL OR up.ExpiresDateUtc>@now)
                AND NOT EXISTS(SELECT 1 FROM IAM.UserPermissionScope sc WHERE sc.UserPermissionId=up.UserPermissionId AND sc.IsDeleted=0 AND (sc.ScopeTypeCode<>'Tenant' OR ISNULL(TRY_CONVERT(uniqueidentifier,sc.ScopeValue),'00000000-0000-0000-0000-000000000000')<>@tenant))))
        ) THROW 53501,'Carrier management access required.',1;

        """;

    public async Task<CarrierIntegrityReport> ReadAsync(Guid tenant, Guid actor, CancellationToken ct)
    {
        const string sql = Access + """
            SELECT f.*,v.TargetCarrierId,v.TargetName,c.CaseId PendingId FROM Agency.CarrierIntegrityFinding f
            LEFT JOIN Agency.VerifiedCarrierRepair v ON f.Kind='Unresolved' AND f.EntityType='Policy' AND v.TenantId=f.TenantId AND v.PolicyId=f.EntityId
            LEFT JOIN Agency.CarrierIntegrityCase c ON c.TenantId=f.TenantId AND c.Kind=f.Kind AND c.EntityId=f.EntityId AND c.EntityType=f.EntityType AND c.StatusCode='Pending' AND c.IsDeleted=0
            WHERE f.TenantId=@tenant ORDER BY f.Kind,f.EntityType,f.Reference,f.EntityId;
            SELECT c.CaseId,c.Kind,c.EntityType,c.EntityId,c.Evidence,c.TargetCarrierId,st.Label Status,c.CreatedDateUtc,c.CreatedByUserId,c.ModifiedByUserId,c.ModifiedDateUtc,
                CAST(IIF(c.StatusCode='Pending',1,0) AS bit) Pending,CAST(IIF(c.StatusCode='Pending' AND c.CreatedByUserId<>@actor,1,0) AS bit) CanDecide,
                u.UserName Requester,e.Reason,d.Reason DecisionReason,reviewer.UserName Reviewer
            FROM Agency.CarrierIntegrityCase c JOIN Agency.CarrierIntegrityStatus st ON st.Code=c.StatusCode
            JOIN Agency.CarrierIntegrityEvent e ON e.TenantId=c.TenantId AND e.CaseId=c.CaseId AND e.StatusCode='Pending'
            LEFT JOIN Agency.CarrierIntegrityEvent d ON d.TenantId=c.TenantId AND d.CaseId=c.CaseId AND d.StatusCode=c.StatusCode AND d.StatusCode<>'Pending'
            LEFT JOIN IAM.[User] u ON u.TenantId=c.TenantId AND u.UserId=c.CreatedByUserId
            LEFT JOIN IAM.[User] reviewer ON reviewer.TenantId=c.TenantId AND reviewer.UserId=c.ModifiedByUserId
            WHERE c.TenantId=@tenant AND c.IsDeleted=0 ORDER BY c.CreatedDateUtc DESC,c.CaseId;
            """;
        using var db = await factory.CreateOpenConnectionAsync(ct);
        using var results = await db.QueryMultipleAsync(new CommandDefinition(sql, new { tenant, actor }, cancellationToken: ct));
        return new((await results.ReadAsync<CarrierFinding>()).AsList(), (await results.ReadAsync<CarrierCase>()).AsList());
    }

    private const string Inspect = """
        DECLARE @source uniqueidentifier,@target uniqueidentifier,@evidence nvarchar(max),@snapshot nvarchar(max);
        SELECT @source=f.CarrierId,@evidence=CONCAT(f.Category,': ',f.Reference,' | ',f.Evidence),@target=v.TargetCarrierId,
          @snapshot=(SELECT v.* FOR JSON PATH, INCLUDE_NULL_VALUES, WITHOUT_ARRAY_WRAPPER)
        FROM Agency.CarrierIntegrityFinding f LEFT JOIN Agency.VerifiedCarrierRepair v
          ON f.Kind='Unresolved' AND f.EntityType='Policy' AND v.TenantId=f.TenantId AND v.PolicyId=f.EntityId
        WHERE f.TenantId=@tenant AND f.Kind=@kind AND f.EntityType=@entityType AND f.EntityId=@entityId;
        IF @target IS NOT NULL SET @evidence=CONCAT(@evidence,' | Verified by ledger, endorsement and renewal. Proposed chain: ',@snapshot);

        """;

    public Task<Guid> SubmitAsync(Guid tenant, Guid actor, CarrierReviewRequest request, CancellationToken ct)
    {
        const string sql = Access + Inspect + """
            IF @evidence IS NULL THROW 53502,'Finding no longer exists. Refresh the center.',1;
            IF EXISTS(SELECT 1 FROM Agency.CarrierIntegrityCase WITH(UPDLOCK) WHERE TenantId=@tenant AND Kind=@kind AND EntityType=@entityType AND EntityId=@entityId AND StatusCode='Pending' AND IsDeleted=0)
                THROW 53502,'A request is already pending.',1;
            DECLARE @id uniqueidentifier=NEWID();
            INSERT Agency.CarrierIntegrityCase(CaseId,TenantId,Kind,EntityType,EntityId,SourceCarrierId,TargetCarrierId,Evidence,Snapshot,StatusCode,CreatedByUserId)
            VALUES(@id,@tenant,@kind,@entityType,@entityId,@source,@target,@evidence,@snapshot,'Pending',@actor);
            INSERT Agency.CarrierIntegrityEvent(TenantId,CaseId,StatusCode,Reason,CreatedByUserId) VALUES(@tenant,@id,'Pending',@reason,@actor);
            SELECT @id;
            """;
        return WriteAsync(tenant, actor, sql, new { request.Kind, request.EntityType, request.EntityId, reason = Validate(request.Reason) }, ct);
    }

    private const string Apply = """
        DECLARE @market uniqueidentifier=JSON_VALUE(@snapshot,'$.SubmissionMarketId'),@quote uniqueidentifier=JSON_VALUE(@snapshot,'$.QuoteId'),
            @bind uniqueidentifier=JSON_VALUE(@snapshot,'$.PolicyBindTransactionId'),@receivable uniqueidentifier=JSON_VALUE(@snapshot,'$.CommissionExpectedReceivableId'),
            @submission uniqueidentifier=JSON_VALUE(@snapshot,'$.SubmissionId');
        UPDATE Submissions.SubmissionMarket SET CarrierId=@target,ModifiedDateUtc=@now,ModifiedByUserId=@actor
        WHERE TenantId=@tenant AND SubmissionMarketId=@market AND SubmissionId=@submission AND CarrierId=@source AND IsDeleted=0;
        IF @@ROWCOUNT<>1 THROW 53502,'Market changed.',1;
        UPDATE Submissions.Quote SET CarrierId=@target,ModifiedDateUtc=@now,ModifiedByUserId=@actor
        WHERE SubmissionId=@submission AND SubmissionMarketId=@market AND QuoteId=@quote AND CarrierId=@source AND IsDeleted=0;
        IF @@ROWCOUNT<>1 THROW 53502,'Quote changed.',1;
        UPDATE Submissions.PolicyBindTransaction SET CarrierId=@target,ModifiedDateUtc=@now,ModifiedByUserId=@actor
        WHERE TenantId=@tenant AND PolicyBindTransactionId=@bind AND PolicyId=@entityId AND CarrierId=@source AND IsDeleted=0;
        IF @@ROWCOUNT<>1 THROW 53502,'Bind changed.',1;
        UPDATE Submissions.BoundPolicy SET CarrierId=@target,ModifiedDateUtc=@now,ModifiedByUserId=@actor
        WHERE TenantId=@tenant AND PolicyId=@entityId AND CarrierId=@source AND IsDeleted=0;
        IF @@ROWCOUNT<>1 THROW 53502,'Policy changed.',1;
        UPDATE Commission.CommissionExpectedReceivable SET CarrierId=@target,ModifiedDateUtc=@now,ModifiedByUserId=@actor
        WHERE TenantId=@tenant AND CommissionExpectedReceivableId=@receivable AND PolicyId=@entityId AND CarrierId=@source AND IsDeleted=0;
        IF @@ROWCOUNT<>1 THROW 53502,'Receivable changed.',1;
        INSERT Submissions.SubmissionActionLog(ActionLogId,TenantId,SubmissionId,ActionCode,Notes,CreatedDateUtc,CreatedByUserId,IsDeleted,ActionSource)
        VALUES(NEWID(),@tenant,@submission,'CarrierReconciled',CONCAT('Approved case ',@id,': ',@source,' to ',@target),@now,@actor,0,'Maintenance');

        """;

    public async Task DecideAsync(Guid tenant, Guid actor, Guid caseId, CarrierReviewDecision decision, CancellationToken ct)
    {
        const string sql = Access + """
            DECLARE @owner uniqueidentifier,@kind varchar(24),@entityType varchar(24),@entityId uniqueidentifier,@saved nvarchar(max),@prior nvarchar(max),@status varchar(16)='Rejected';
            SELECT @owner=CreatedByUserId,@kind=Kind,@entityType=EntityType,@entityId=EntityId,@saved=Snapshot,@prior=Evidence
            FROM Agency.CarrierIntegrityCase WITH(UPDLOCK) WHERE CaseId=@id AND TenantId=@tenant AND StatusCode='Pending' AND IsDeleted=0;
            IF @owner IS NULL THROW 53502,'Request not available or already decided.',1;
            IF @owner=@actor THROW 53501,'A different authorized reviewer is required.',1;
            IF @approve=1
            BEGIN
            """ + "\n" + Inspect + """
                IF @evidence IS NULL SET @status='Closed';
                ELSE IF @prior COLLATE Latin1_General_100_BIN2<>@evidence OR @saved COLLATE Latin1_General_100_BIN2<>@snapshot
                    THROW 53502,'Evidence changed. Reject this request and submit a fresh review.',1;
                ELSE IF @target IS NULL SET @status='Review';
                ELSE BEGIN
            """ + "\n" + Apply + """
                    SET @status='Applied';
                END;
            END;
            UPDATE Agency.CarrierIntegrityCase SET StatusCode=@status,ModifiedByUserId=@actor,ModifiedDateUtc=@now WHERE TenantId=@tenant AND CaseId=@id AND StatusCode='Pending';
            IF @@ROWCOUNT<>1 THROW 53502,'Request changed.',1;
            INSERT Agency.CarrierIntegrityEvent(TenantId,CaseId,StatusCode,Reason,CreatedByUserId) VALUES(@tenant,@id,@status,@reason,@actor);
            SELECT @id;
            """;
        await WriteAsync(tenant, actor, sql, new { id = caseId, approve = decision.Approve ?? throw new ArgumentException("Choose a decision."), reason = Validate(decision.Reason) }, ct);
    }

    private static string Validate(string reason) => string.IsNullOrWhiteSpace(reason) || reason.Length > 1000
        ? throw new ArgumentException("Provide a reason of up to 1,000 characters.") : reason.Trim();

    private async Task<Guid> WriteAsync(Guid tenant, Guid actor, string sql, object args, CancellationToken ct)
    {
        using var db = await factory.CreateOpenConnectionAsync(ct);
        using var transaction = db.BeginTransaction(IsolationLevel.Serializable);
        var parameters = new DynamicParameters(args);
        parameters.Add("tenant", tenant);
        parameters.Add("actor", actor);
        var id = await db.QuerySingleAsync<Guid>(new CommandDefinition(sql, parameters, transaction, cancellationToken: ct));
        transaction.Commit();
        return id;
    }
}
