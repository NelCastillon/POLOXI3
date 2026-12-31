using Ams.Api.Security;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[Authorize, ApiController, Route("api/communications/directory")]
public sealed class CommunicationDirectoryController(ISqlConnectionFactory factory) : ControllerBase
{
    [HttpGet("threads/{threadId:guid}")]
    public async Task<IActionResult> Related(Guid threadId, CancellationToken ct)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenant || AuthenticatedRequestContext.GetUserId(User) is not Guid actor) return Forbid();
        var admin = AuthenticatedRequestContext.HasIntelligenceAdministratorRole(User);
        var permissions = AuthenticatedRequestContext.GetGrantedPermissions(User);
        if (!admin && !permissions.Contains("ACCOUNT_VIEW") && !permissions.Contains("CRM.ACCOUNTS.READ")) return Ok(Array.Empty<CommunicationChoice>());
        using var db = await factory.CreateOpenConnectionAsync(ct);
        var rows = await db.QueryAsync<CommunicationChoice>(new CommandDefinition("""
            WITH Parent AS (SELECT a.AccountId,a.AccountName,t.ContactId,t.PolicyId FROM Comms.MessageThread t
              JOIN Client.Account a ON a.TenantId=t.TenantId AND a.AccountId=TRY_CONVERT(uniqueidentifier,t.AccountId) AND a.IsDeleted=0
              JOIN IAM.[User] u ON u.TenantId=t.TenantId AND u.UserId=@actor AND u.IsDeleted=0 AND u.IsActive=1
              WHERE t.ThreadId=@threadId AND t.TenantId=@tenant AND t.IsDeleted=0 AND LEN(t.AccountId)=36),
            Links AS (
              SELECT 'Account' Kind,AccountName Label,AccountId Id FROM Parent
              UNION ALL SELECT 'Contact',CONCAT(c.FirstName,' ',c.LastName),c.ContactId FROM Parent p JOIN Client.Contact c ON c.TenantId=@tenant AND c.ContactId=p.ContactId AND c.IsDeleted=0
                AND (c.AccountId=p.AccountId OR EXISTS(SELECT 1 FROM Client.AccountContact ac WHERE ac.TenantId=@tenant AND ac.ContactId=p.ContactId AND ac.AccountId=p.AccountId AND ac.IsActive=1 AND ac.IsDeleted=0))
              UNION ALL SELECT 'Policy',b.PolicyNumber,b.PolicyId FROM Parent p JOIN Submissions.BoundPolicy b ON b.TenantId=@tenant AND b.AccountId=p.AccountId AND b.IsDeleted=0 WHERE @policy=1 AND (p.PolicyId IS NULL OR p.PolicyId=b.PolicyId)
              UNION ALL SELECT 'Claim',c.ClaimNumber,c.ClaimId FROM Parent p JOIN Claims.Claim c ON c.TenantId=@tenant AND c.AccountId=p.AccountId AND c.IsDeleted=0 WHERE @claim=1 AND (p.PolicyId IS NULL OR p.PolicyId=c.PolicyId)
                AND (c.PolicyId IS NULL OR EXISTS (SELECT 1 FROM Submissions.BoundPolicy b WHERE b.TenantId=@tenant AND b.AccountId=p.AccountId AND b.PolicyId=c.PolicyId AND b.IsDeleted=0))
            ) SELECT Kind,Label,CONVERT(nvarchar(36),Id) [Key],CAST(NULL AS nvarchar(1)) Channel,CAST(NULL AS nvarchar(1)) Body FROM Links ORDER BY Kind,Label;
            """, new { tenant, actor, threadId, policy=admin || permissions.Contains("POLICY_VIEW") || permissions.Contains("Policy.View"), claim=admin || permissions.Contains("CLAIM_VIEW") }, cancellationToken: ct));
        return Ok(rows);
    }

    [HttpGet]
    public async Task<IActionResult> Get(bool conversations, CancellationToken ct)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenant || tenant == Guid.Empty ||
            AuthenticatedRequestContext.GetUserId(User) is not Guid actor) return Forbid();
        const string sql = """
            WITH Options AS (
                SELECT *, ROW_NUMBER() OVER(PARTITION BY OptionGroupCode,OptionCode ORDER BY TenantId DESC,ModifiedDateUtc DESC,OperationalOptionId) rn
                FROM Platform.OperationalOption WHERE (TenantId IS NULL OR TenantId=@tenant)
                AND (OptionGroupCode LIKE 'Comms.%' OR OptionGroupCode IN ('WorkPriority','NotificationStatus')) AND IsDeleted=0
            ), Staff AS (
                SELECT u.UserId,COALESCE(NULLIF(TRIM(u.DisplayName),''),NULLIF(TRIM(u.FullName),''),u.UserName) Label
                FROM IAM.[User] u WHERE u.TenantId=@tenant AND u.IsDeleted=0 AND u.IsActive=1
            ), Choices AS (
                SELECT REPLACE(OptionGroupCode,'Comms.','') Kind,DisplayName Label,CAST(NULL AS nvarchar(50)) [Key],
                    CAST(NULL AS nvarchar(80)) Channel,CAST(NULL AS nvarchar(max)) Body,SortOrder FROM Options WHERE rn=1 AND IsActive=1
                UNION ALL SELECT 'Actor',Label,NULL,NULL,NULL,0 FROM Staff WHERE UserId=@actor
                UNION ALL SELECT 'Agent',Label,NULL,NULL,NULL,0 FROM Staff
                UNION ALL SELECT DISTINCT CASE r.RoleCode WHEN 'PRODUCER' THEN 'Producer' WHEN 'CSR' THEN 'CSR' ELSE 'Supervisor' END,s.Label,NULL,NULL,NULL,0
                    FROM Staff s JOIN IAM.UserRole ur ON ur.UserId=s.UserId AND ur.TenantId=@tenant
                    JOIN IAM.Role r ON r.RoleId=ur.RoleId AND (r.TenantId=@tenant OR r.TenantId IS NULL)
                    WHERE ur.IsActive=1 AND ur.IsDeleted=0 AND r.IsActive=1 AND r.IsDeleted=0
                    AND (ur.EffectiveStartDateUtc IS NULL OR ur.EffectiveStartDateUtc<=SYSUTCDATETIME())
                    AND (ur.EffectiveEndDateUtc IS NULL OR ur.EffectiveEndDateUtc>SYSUTCDATETIME())
                    AND r.RoleCode IN ('PRODUCER','CSR','MANAGER','SERVICE_MANAGER','TENANT_ADMIN')
                UNION ALL SELECT 'Branch',BranchName,NULL,NULL,NULL,0 FROM Core.Branch WHERE TenantId=@tenant AND IsActive=1 AND IsDeleted=0
                UNION ALL SELECT 'Account',AccountName,CONVERT(nvarchar(36),AccountId),NULL,NULL,0 FROM Client.Account WHERE @conversations=1 AND TenantId=@tenant AND IsDeleted=0
                UNION ALL SELECT 'Contact',TRIM(CONCAT(c.FirstName,' ',c.LastName)),CONVERT(nvarchar(36),c.ContactId),CONVERT(nvarchar(36),a.AccountId),NULL,0
                    FROM Client.Account a JOIN Client.Contact c ON c.TenantId=a.TenantId AND c.IsDeleted=0 AND (c.AccountId=a.AccountId OR EXISTS
                      (SELECT 1 FROM Client.AccountContact ac WHERE ac.TenantId=a.TenantId AND ac.AccountId=a.AccountId AND ac.ContactId=c.ContactId AND ac.IsActive=1 AND ac.IsDeleted=0))
                    WHERE @conversations=1 AND a.TenantId=@tenant AND a.IsDeleted=0
                UNION ALL SELECT 'Template',Name,CONVERT(nvarchar(36),TemplateId),Channel,CASE WHEN @conversations=1 THEN Body END,0 FROM Comms.Template
                    WHERE TenantId=@tenant AND IsDeleted=0 AND Status='Active' AND ApprovalStatus='Approved' AND ComplianceStatus='Clear'
            ) SELECT Kind,Label,[Key],Channel,Body FROM Choices WHERE NULLIF(TRIM(Label),'') IS NOT NULL ORDER BY Kind,SortOrder,Label,[Key];
            """;
        using var db = await factory.CreateOpenConnectionAsync(ct);
        var rows = await db.QueryAsync<CommunicationChoice>(new CommandDefinition(sql, new { tenant, actor, conversations }, cancellationToken: ct));
        if (!rows.Any(x => x.Kind == "Actor")) return Forbid();
        return Ok(new CommunicationDirectory { Choices = rows.AsList() });
    }
}