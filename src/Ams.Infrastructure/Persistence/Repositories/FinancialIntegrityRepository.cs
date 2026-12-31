using System.Data;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.Finance;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class FinancialIntegrityRepository(ISqlConnectionFactory factory) : IFinancialIntegrityRepository
{
    private const string Access = """
        SET NOCOUNT ON;
        DECLARE @now datetime2=SYSUTCDATETIME(), @manager bit=0;
        IF NOT EXISTS(SELECT 1 FROM IAM.[User] u JOIN Core.Tenant t ON t.TenantId=u.TenantId WHERE u.UserId=@actor AND u.TenantId=@tenant AND u.IsActive=1 AND u.IsDeleted=0 AND t.IsActive=1 AND t.IsDeleted=0)
            THROW 53601,'Inactive tenant or user.',1;
        DECLARE @roles TABLE(RoleId uniqueidentifier,RoleCode nvarchar(256));
        INSERT @roles SELECT r.RoleId,r.RoleCode FROM IAM.UserRole ur JOIN IAM.Role r ON r.RoleId=ur.RoleId AND r.TenantId=ur.TenantId
        WHERE ur.TenantId=@tenant AND ur.UserId=@actor AND ur.IsActive=1 AND ur.IsDeleted=0 AND r.IsActive=1 AND r.IsDeleted=0
          AND (ur.EffectiveStartDateUtc IS NULL OR ur.EffectiveStartDateUtc<=@now) AND (ur.EffectiveEndDateUtc IS NULL OR ur.EffectiveEndDateUtc>@now)
          AND (ur.ScopeTypeCode IS NULL OR ur.ScopeTypeCode='Tenant') AND (ur.ScopeValue IS NULL OR TRY_CONVERT(uniqueidentifier,ur.ScopeValue)=@tenant);
        IF EXISTS(SELECT 1 FROM @roles WHERE RoleCode='TENANT_ADMIN') SET @manager=1;
        ELSE BEGIN
            IF NOT EXISTS(SELECT 1 FROM @roles WHERE RoleCode='ACCOUNTING') THROW 53601,'Accounting role required.',1;
            DECLARE @permissions TABLE(Code nvarchar(128));
            INSERT @permissions SELECT p.PermissionCode FROM IAM.Permission p WHERE p.TenantId=@tenant AND p.IsActive=1 AND p.IsDeleted=0
              AND p.PermissionCode IN ('FINANCE_MANAGE','FINANCE_VIEW','BILLING_VIEW','COMMISSION_VIEW')
              AND NOT EXISTS(SELECT 1 FROM IAM.UserPermissionOverride o WHERE o.PermissionId=p.PermissionId AND o.UserId=@actor AND o.IsAllowed=0 AND (o.EffectiveStartDateUtc IS NULL OR o.EffectiveStartDateUtc<=@now) AND (o.EffectiveEndDateUtc IS NULL OR o.EffectiveEndDateUtc>@now))
              AND NOT EXISTS(SELECT 1 FROM IAM.UserPermission up WHERE up.TenantId=@tenant AND up.PermissionId=p.PermissionId AND up.UserId=@actor AND up.IsDeleted=0 AND up.IsGranted=0 AND (up.EffectiveStartDateUtc IS NULL OR up.EffectiveStartDateUtc<=@now) AND (up.ExpiresDateUtc IS NULL OR up.ExpiresDateUtc>@now))
              AND (EXISTS(SELECT 1 FROM IAM.RolePermission rp JOIN @roles r ON r.RoleId=rp.RoleId WHERE rp.TenantId=@tenant AND rp.PermissionId=p.PermissionId AND rp.IsAllowed=1 AND rp.IsDeleted=0)
                OR EXISTS(SELECT 1 FROM IAM.UserPermission up WHERE up.TenantId=@tenant AND up.PermissionId=p.PermissionId AND up.UserId=@actor AND up.IsDeleted=0 AND up.IsGranted=1 AND (up.EffectiveStartDateUtc IS NULL OR up.EffectiveStartDateUtc<=@now) AND (up.ExpiresDateUtc IS NULL OR up.ExpiresDateUtc>@now)
                  AND NOT EXISTS(SELECT 1 FROM IAM.UserPermissionScope sc WHERE sc.UserPermissionId=up.UserPermissionId AND sc.IsDeleted=0 AND (sc.ScopeTypeCode<>'Tenant' OR ISNULL(TRY_CONVERT(uniqueidentifier,sc.ScopeValue),'00000000-0000-0000-0000-000000000000')<>@tenant))));
            IF (SELECT COUNT(DISTINCT Code) FROM @permissions WHERE Code IN ('FINANCE_VIEW','BILLING_VIEW','COMMISSION_VIEW'))<>3 THROW 53601,'Financial read permissions required.',1;
            IF EXISTS(SELECT 1 FROM @permissions WHERE Code='FINANCE_MANAGE') SET @manager=1;
        END;

        """;

    public async Task<FinancialReport> ReadAsync(Guid tenant, Guid actor, CancellationToken ct)
    {
        const string sql = Access + """
            SELECT Area,EntityId,Evidence INTO #findings FROM Finance.IntegrityFinding WHERE TenantId=@tenant;
            SELECT f.*,c.CaseId OpenCaseId FROM #findings f LEFT JOIN Finance.IntegrityCase c ON c.TenantId=@tenant AND c.Area=f.Area AND c.EntityId=f.EntityId AND c.StatusCode IN ('Pending','Review') AND c.IsDeleted=0 ORDER BY f.Area,f.EntityId;
            SELECT c.CaseId,c.Area,c.EntityId,c.Evidence,f.Evidence CurrentEvidence,c.StatusCode,s.Label,
                CAST(IIF(@manager=1 AND c.CreatedByUserId<>@actor,1,0) AS bit) CanDecide,u.UserName Requester,c.CreatedDateUtc,e.Reason
            FROM Finance.IntegrityCase c JOIN Finance.IntegrityStatus s ON s.Code=c.StatusCode
            JOIN Finance.IntegrityEvent e ON e.CaseId=c.CaseId AND e.TenantId=c.TenantId AND e.StatusCode='Pending'
            JOIN IAM.[User] u ON u.UserId=c.CreatedByUserId AND u.TenantId=c.TenantId
            LEFT JOIN #findings f ON f.Area=c.Area AND f.EntityId=c.EntityId
            WHERE c.TenantId=@tenant AND c.IsDeleted=0 AND c.StatusCode IN ('Pending','Review') ORDER BY c.CreatedDateUtc,c.CaseId;
            SELECT e.CaseId,c.Area,c.EntityId,s.Label,u.UserName Actor,e.CreatedDateUtc,e.Reason,e.Evidence
            FROM Finance.IntegrityEvent e JOIN Finance.IntegrityCase c ON c.TenantId=e.TenantId AND c.CaseId=e.CaseId
            JOIN Finance.IntegrityStatus s ON s.Code=e.StatusCode JOIN IAM.[User] u ON u.UserId=e.CreatedByUserId AND u.TenantId=e.TenantId
            WHERE e.TenantId=@tenant ORDER BY e.CreatedDateUtc DESC,e.EventId;
            """;
        using var db = await factory.CreateOpenConnectionAsync(ct);
        using var result = await db.QueryMultipleAsync(new CommandDefinition(sql, new { tenant, actor }, cancellationToken: ct));
        return new((await result.ReadAsync<FinancialFinding>()).AsList(), (await result.ReadAsync<FinancialReview>()).AsList(), (await result.ReadAsync<FinancialEvent>()).AsList());
    }

    public Task<Guid> SubmitAsync(Guid tenant, Guid actor, FinancialReviewRequest request, CancellationToken ct)
    {
        if (request.EntityId == Guid.Empty || string.IsNullOrWhiteSpace(request.Area) || request.Area.Length > 100 || string.IsNullOrWhiteSpace(request.Evidence))
            throw new ArgumentException("Select a current finding.");
        return WriteAsync(tenant, actor, new { id = Guid.NewGuid(), area = request.Area, entityId = request.EntityId, expected = request.Evidence, approve = (bool?)null, status = (string?)null }, request.Reason, ct);
    }

    public Task<Guid> DecideAsync(Guid tenant, Guid actor, Guid id, FinancialDecision decision, CancellationToken ct) =>
        WriteAsync(tenant, actor, new { id, area = (string?)null, entityId = (Guid?)null, expected = decision.CurrentEvidence, approve = decision.Approve ?? throw new ArgumentException("Select a decision."), status = decision.StatusCode }, decision.Reason, ct);

    private async Task<Guid> WriteAsync(Guid tenant, Guid actor, object args, string reason, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000) throw new ArgumentException("Enter a reason of up to 1,000 characters.");
        const string sql = Access + """
            DECLARE @prior varchar(12),@next varchar(12),@owner uniqueidentifier,@original nvarchar(max),@fresh nvarchar(max),@canonical nvarchar(100);
            IF @approve IS NOT NULL BEGIN
                IF @manager=0 THROW 53601,'Manager approval required.',1;
                SELECT @prior=StatusCode,@owner=CreatedByUserId,@area=Area,@entityId=EntityId,@original=Evidence
                FROM Finance.IntegrityCase WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenant AND CaseId=@id AND IsDeleted=0 AND StatusCode IN ('Pending','Review');
                IF @prior IS NULL OR @status IS NULL OR @prior<>@status THROW 53602,'Case changed. Refresh the queue.',1;
                IF @owner=@actor THROW 53601,'Independent decision required.',1;
            END;
            SELECT @canonical=Area,@fresh=Evidence FROM Finance.IntegrityFinding WHERE TenantId=@tenant AND Area=@area AND EntityId=@entityId;
            IF ISNULL(@fresh,N'') COLLATE Latin1_General_100_BIN2 <> ISNULL(@expected,N'') OR DATALENGTH(ISNULL(@fresh,N''))<>DATALENGTH(ISNULL(@expected,N''))
                THROW 53602,'Evidence changed. Refresh before proceeding.',1;
            IF @approve IS NULL BEGIN
                IF @fresh IS NULL THROW 53602,'Finding no longer present.',1;
                IF EXISTS(SELECT 1 FROM Finance.IntegrityCase WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenant AND Area=@canonical AND EntityId=@entityId AND IsDeleted=0 AND StatusCode IN ('Pending','Review')) THROW 53602,'Already open.',1;
                SET @next='Pending';
                INSERT Finance.IntegrityCase(CaseId,TenantId,Area,EntityId,Evidence,CreatedByUserId) VALUES(@id,@tenant,@canonical,@entityId,@fresh,@actor);
            END ELSE BEGIN
                IF @approve=1 AND @fresh IS NOT NULL AND (@prior='Review' OR @original COLLATE Latin1_General_100_BIN2<>@fresh OR DATALENGTH(@original)<>DATALENGTH(@fresh))
                    THROW 53602,'Finding is unresolved or changed. Review the evidence before resubmitting.',1;
                SET @next=CASE WHEN @approve=0 THEN 'Rejected' WHEN @fresh IS NULL THEN 'Closed' ELSE 'Review' END;
                UPDATE Finance.IntegrityCase SET StatusCode=@next,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@actor WHERE TenantId=@tenant AND CaseId=@id AND StatusCode=@prior;
                IF @@ROWCOUNT<>1 THROW 53602,'Case changed.',1;
            END;
            INSERT Finance.IntegrityEvent(TenantId,CaseId,StatusCode,Reason,Evidence,CreatedByUserId) VALUES(@tenant,@id,@next,@reason,COALESCE(@fresh,N'No current finding'),@actor);
            SELECT @id;
            """;
        using var db = await factory.CreateOpenConnectionAsync(ct);
        using var tx = db.BeginTransaction(IsolationLevel.Serializable);
        var parameters = new DynamicParameters(args);
        parameters.Add("tenant", tenant);
        parameters.Add("actor", actor);
        parameters.Add("reason", reason.Trim());
        var id = await db.QuerySingleAsync<Guid>(new CommandDefinition(sql, parameters, tx, cancellationToken: ct));
        tx.Commit();
        return id;
    }
}
