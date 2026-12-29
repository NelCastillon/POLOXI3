using Ams.Api.Security;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController, Authorize, Route("api/communications/campaigns/{campaignId:guid}")]
public sealed class CampaignDispatchController(ISqlConnectionFactory factory) : ControllerBase
{
    private bool CanManage(Guid tenantId) => AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
        && AuthenticatedRequestContext.GetUserId(User) is not null
        && AuthenticatedRequestContext.GetGrantedPermissions(User).Any(p => p is "NAV_ALL" or "MARKETING_MANAGE" or "COMMUNICATION_MANAGE" or "COMMUNICATIONS_MANAGE");

    [HttpGet("recipients")]
    public async Task<IActionResult> GetRecipients(Guid campaignId, [FromQuery] Guid tenantId, CancellationToken ct)
    {
        if (!CanManage(tenantId)) return Forbid();
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        if (!await cn.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM Comms.Campaign WHERE TenantId=@tenantId AND CampaignId=@campaignId AND IsDeleted=0) THEN 1 ELSE 0 END AS BIT)", new { tenantId, campaignId }, cancellationToken: ct))) return NotFound();
        return Ok(await cn.QueryAsync<CampaignRecipientDto>(new CommandDefinition("SELECT * FROM Comms.CampaignRecipientEligibility WHERE TenantId=@tenantId AND CampaignId=@campaignId ORDER BY ContactName", new { tenantId, campaignId }, cancellationToken: ct)));
    }

    [HttpGet("recipient-candidates")]
    public async Task<IActionResult> GetCandidates(Guid campaignId, [FromQuery] Guid tenantId, [FromQuery] bool renewals, [FromQuery] string? search, CancellationToken ct)
    {
        if (!CanManage(tenantId)) return Forbid();
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        const string sql = """
SELECT TOP(100) c.ContactId,a.AccountId,c.Email,CONCAT(c.FirstName,N' ',c.LastName) ContactName,a.AccountName,rc.RetentionCaseId
FROM Client.Account a JOIN Client.Contact c ON c.TenantId=a.TenantId AND c.IsDeleted=0
AND (c.AccountId=a.AccountId OR EXISTS(SELECT 1 FROM Client.AccountContact ac WHERE ac.TenantId=a.TenantId AND ac.AccountId=a.AccountId AND ac.ContactId=c.ContactId AND ac.IsActive=1 AND ac.IsDeleted=0))
LEFT JOIN Renewal.RetentionCase rc ON @renewals=1 AND rc.TenantId=a.TenantId AND rc.AccountId=a.AccountId AND rc.IsDeleted=0 AND rc.CompletedDateUtc IS NULL
WHERE a.TenantId=@tenantId AND a.IsDeleted=0 AND NULLIF(c.Email,N'') IS NOT NULL AND (@renewals=0 OR rc.RetentionCaseId IS NOT NULL)
AND EXISTS(SELECT 1 FROM Comms.Campaign WHERE TenantId=@tenantId AND CampaignId=@campaignId AND IsDeleted=0)
AND (@search IS NULL OR CONCAT(a.AccountName,N' ',c.FirstName,N' ',c.LastName,N' ',c.Email) LIKE N'%'+@search+N'%')
ORDER BY a.AccountName,c.LastName,c.ContactId;
""";
        return Ok(await cn.QueryAsync<CampaignRecipientDto>(new CommandDefinition(sql, new { tenantId, campaignId, renewals, search }, cancellationToken: ct)));
    }

    [HttpPost("recipients")]
    public async Task<IActionResult> ApproveRecipient(Guid campaignId, [FromQuery] Guid tenantId, ApproveCampaignRecipientRequest request, CancellationToken ct)
    {
        if (!CanManage(tenantId)) return Forbid();
        if (request.AccountId == Guid.Empty || request.ContactId == Guid.Empty || request.RetentionCaseId == Guid.Empty) return BadRequest("Valid account/contact and optional renewal case IDs are required.");
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        using var tx = cn.BeginTransaction();
        const string sql = """
IF NOT EXISTS(SELECT 1 FROM Comms.Campaign WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND CampaignId=@campaignId AND IsDeleted=0 AND Status IN(N'Draft',N'Scheduled',N'Paused')) SELECT 0;
ELSE IF NOT EXISTS(SELECT 1 FROM Client.Contact c JOIN Client.Account a ON a.TenantId=c.TenantId AND a.AccountId=@AccountId AND a.IsDeleted=0 WHERE c.TenantId=@tenantId AND c.ContactId=@ContactId AND c.IsDeleted=0 AND (c.AccountId=a.AccountId OR EXISTS(SELECT 1 FROM Client.AccountContact ac WHERE ac.TenantId=@tenantId AND ac.ContactId=c.ContactId AND ac.AccountId=a.AccountId AND ac.IsActive=1 AND ac.IsDeleted=0))) SELECT 0;
ELSE IF @RetentionCaseId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Renewal.RetentionCase WHERE TenantId=@tenantId AND RetentionCaseId=@RetentionCaseId AND AccountId=@AccountId AND IsDeleted=0 AND CompletedDateUtc IS NULL) SELECT 0;
ELSE
BEGIN
 IF NOT EXISTS(SELECT 1 FROM Comms.CampaignRecipient WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND CampaignId=@campaignId AND ContactId=@ContactId AND IsDeleted=0)
 INSERT Comms.CampaignRecipient(CampaignRecipientId,TenantId,CampaignId,AccountId,ContactId,RetentionCaseId,IsApproved,ApprovedDateUtc,ApprovedByUserId,CreatedDateUtc,CreatedByUserId,IsDeleted)
 VALUES(NEWID(),@tenantId,@campaignId,@AccountId,@ContactId,@RetentionCaseId,1,SYSUTCDATETIME(),@actor,SYSUTCDATETIME(),@actor,0);
 ELSE UPDATE Comms.CampaignRecipient SET AccountId=@AccountId,RetentionCaseId=@RetentionCaseId,IsApproved=1,ApprovedDateUtc=SYSUTCDATETIME(),ApprovedByUserId=@actor,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@actor WHERE TenantId=@tenantId AND CampaignId=@campaignId AND ContactId=@ContactId AND IsDeleted=0 AND NotificationId IS NULL;
 SELECT 1;
END;
""";
        var valid = await cn.ExecuteScalarAsync<int>(new CommandDefinition(sql, new { tenantId, campaignId, request.AccountId, request.ContactId, request.RetentionCaseId, actor = AuthenticatedRequestContext.GetUserId(User) }, tx, cancellationToken: ct));
        if (valid == 0) return NotFound();
        tx.Commit();
        return NoContent();
    }

    [HttpPost("dispatch")]
    public async Task<IActionResult> Dispatch(Guid campaignId, [FromQuery] Guid tenantId, CancellationToken ct)
    {
        if (!CanManage(tenantId)) return Forbid();
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        using var tx = cn.BeginTransaction();
        var campaign = await cn.QuerySingleOrDefaultAsync<CommunicationCampaignDto>(new CommandDefinition("SELECT * FROM Comms.Campaign WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND CampaignId=@campaignId AND IsDeleted=0", new { tenantId, campaignId }, tx, cancellationToken: ct));
        if (campaign is null) return NotFound();
        if (campaign.Type != "Email" || string.IsNullOrWhiteSpace(campaign.Subject) || campaign.Subject.Length > 200 || string.IsNullOrWhiteSpace(campaign.Description) || !campaign.SuppressOptOut || campaign.SendFollowUp || campaign.AbTestSubject)
            return BadRequest("Email campaign requires subject (up to 200 characters), content, opt-out suppression; automatic follow-up and A/B testing are not supported by this dispatch.");
        if (campaign.Status is not ("Draft" or "Scheduled" or "Paused" or "Active")) return Conflict("Campaign is not dispatchable.");
        if (campaign.EndDate < DateTime.UtcNow) return Conflict("Campaign end date has passed.");
        if (campaign.ScheduledDateUtc > DateTime.UtcNow) return Conflict("Scheduled time has not arrived. Launch again when due.");
        var provider = await cn.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM Core.NotificationDeliveryProvider WHERE (TenantId=@tenantId OR TenantId IS NULL) AND ChannelCode=N'Email' AND IsActive=1 AND IsDeleted=0 AND EndpointReference LIKE N'smtp://%' AND SenderAddress<>N'') THEN 1 ELSE 0 END AS BIT)", new { tenantId }, tx, cancellationToken: ct));
        if (!provider) return Conflict("Configure an active SMTP provider before dispatch.");
        const string sql = """
DECLARE @Queued INT=0;
DECLARE @Candidates TABLE(RecipientId UNIQUEIDENTIFIER,NotificationId UNIQUEIDENTIFIER,Email NVARCHAR(254));
INSERT @Candidates
SELECT CampaignRecipientId,NEWID(),Email FROM (
 SELECT *,ROW_NUMBER() OVER(PARTITION BY LOWER(LTRIM(RTRIM(Email))) ORDER BY CampaignRecipientId) rn
 FROM Comms.CampaignRecipientEligibility WHERE TenantId=@tenantId AND CampaignId=@campaignId AND NotificationId IS NULL AND ConsentEligible=1 AND WithinContactHours=1 AND RecentlyContacted=0
) eligible WHERE rn=1 AND NOT EXISTS(SELECT 1 FROM Core.Notification n WHERE n.TenantId=@tenantId AND n.EntityName=N'Campaign' AND n.EntityId=@campaignId AND n.RecipientAddress=eligible.Email AND n.IsDeleted=0);
INSERT Core.Notification(NotificationId,TenantId,RecipientUserId,ChannelCode,RecipientAddress,ReplyToAddress,Subject,Body,IsBodyHtml,EntityName,EntityId,StatusCode,IsRead,Priority,Category,DeliveryProvider,DeliveryStatus,PolicyStatus,SyncStatus,AttemptCount,NextAttemptDateUtc,MaxAttempts,ExternalCorrelationId,CreatedDateUtc,CreatedByUserId,IsDeleted)
SELECT NotificationId,@tenantId,'00000000-0000-0000-0000-000000000000',N'Email',Email,NULLIF(@ReplyToEmail,N''),@Subject,@Description,0,N'Campaign',@campaignId,N'Queued',0,N'Normal',N'Campaign',N'PLATFORM_SMTP',N'Queued',N'Compliant',N'Synced',0,SYSUTCDATETIME(),5,CONCAT(N'campaign:',@campaignId,N':',RecipientId),SYSUTCDATETIME(),@actor,0 FROM @Candidates;
SET @Queued=@@ROWCOUNT;
UPDATE r SET NotificationId=c.NotificationId,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@actor FROM Comms.CampaignRecipient r JOIN @Candidates c ON c.RecipientId=r.CampaignRecipientId WHERE r.TenantId=@tenantId;
IF @Queued>0 UPDATE Comms.Campaign SET Status=N'Active',ModifiedDateUtc=SYSUTCDATETIME() WHERE TenantId=@tenantId AND CampaignId=@campaignId;
SELECT @Queued;
""";
        var queued = await cn.ExecuteScalarAsync<int>(new CommandDefinition(sql, new { tenantId, campaignId, campaign.Subject, campaign.Description, campaign.ReplyToEmail, actor = AuthenticatedRequestContext.GetUserId(User) }, tx, cancellationToken: ct));
        tx.Commit();
        return Ok(new { queued, message = queued > 0 ? "Queued for worker dispatch; not yet sent." : "No new eligible recipients. Review consent, contact hours, recent contact and existing notifications." });
    }

    [HttpPost("recipients/{recipientId:guid}/revoke")]
    public async Task<IActionResult> Revoke(Guid campaignId, Guid recipientId, [FromQuery] Guid tenantId, CancellationToken ct)
    {
        if (!CanManage(tenantId)) return Forbid();
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        var affected = await cn.ExecuteAsync(new CommandDefinition("UPDATE Comms.CampaignRecipient SET IsApproved=0,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@actor WHERE TenantId=@tenantId AND CampaignId=@campaignId AND CampaignRecipientId=@recipientId AND IsDeleted=0;", new { tenantId, campaignId, recipientId, actor = AuthenticatedRequestContext.GetUserId(User) }, cancellationToken: ct));
        return affected == 0 ? NotFound() : NoContent();
    }
}
