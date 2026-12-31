using Ams.Api.Security;
using Ams.Application.Common.Dtos;
using Dapper;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

public sealed partial class CampaignDispatchController
{
    private const string SegmentLookup = """
SELECT TOP(2) s.Name,s.Rules,s.IsDynamic,c.Status
FROM Comms.Campaign c JOIN Marketing.Segment s ON s.TenantId=c.TenantId AND s.Name=c.Segment AND s.IsDeleted=0
WHERE c.TenantId=@tenantId AND c.CampaignId=@campaignId AND c.IsDeleted=0;
""";

    private const string SegmentMatches = """
SELECT c.ContactId,a.AccountId,LTRIM(RTRIM(c.Email)) Email,CONCAT(c.FirstName,N' ',c.LastName) ContactName,a.AccountName,rc.RetentionCaseId
FROM Client.Account a JOIN Client.Contact c ON c.TenantId=a.TenantId AND c.AccountId=a.AccountId AND c.IsDeleted=0
OUTER APPLY(SELECT TOP(1) r.RetentionCaseId FROM Renewal.RetentionCase r WHERE @renewals=1 AND r.TenantId=a.TenantId AND r.AccountId=a.AccountId AND r.IsDeleted=0 AND r.CompletedDateUtc IS NULL ORDER BY r.RetentionCaseId) rc
WHERE a.TenantId=@tenantId AND a.IsDeleted=0 AND LEN(LTRIM(RTRIM(c.Email))) BETWEEN 1 AND 254
AND (@renewals=0 OR rc.RetentionCaseId IS NOT NULL)
AND NOT EXISTS(SELECT 1 FROM Comms.CampaignRecipient r WHERE r.TenantId=a.TenantId AND r.CampaignId=@campaignId AND r.ContactId=c.ContactId AND r.IsDeleted=0)
""";

    [HttpGet("segment-preview")]
    public async Task<IActionResult> PreviewSegment(Guid campaignId, [FromQuery] Guid tenantId, [FromQuery] bool renewals, CancellationToken ct)
    {
        if (!CanManage(tenantId)) return Forbid();
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        using var tx = cn.BeginTransaction(System.Data.IsolationLevel.Serializable);
        var segments = (await cn.QueryAsync<SegmentSource>(new CommandDefinition(SegmentLookup, new { tenantId, campaignId }, tx, cancellationToken: ct))).AsList();
        if (segments.Count != 1 || !segments[0].IsDynamic) return Conflict("Select a uniquely named dynamic segment with supported rules.");
        if (segments[0].Status is not ("Draft" or "Scheduled" or "Paused")) return Conflict("Only draft, scheduled, or paused campaigns can add audience members.");
        try
        {
            var (predicate, parameters) = CampaignSegmentRules.Compile(segments[0].Rules);
            parameters.AddDynamicParams(new { tenantId, campaignId, renewals });
            var contacts = (await cn.QueryAsync<CampaignRecipientDto>(new CommandDefinition($"SELECT TOP(100) * FROM ({SegmentMatches} AND ({predicate})) matched ORDER BY AccountName,ContactName,ContactId;", parameters, tx, cancellationToken: ct))).AsList();
            tx.Commit();
            return Ok(new CampaignSegmentPreviewDto(segments[0].Name, contacts));
        }
        catch (ArgumentException ex) { return BadRequest(ex.Message); }
    }

    [HttpPost("segment-approvals")]
    public async Task<IActionResult> ApproveSegment(Guid campaignId, [FromQuery] Guid tenantId, ApproveCampaignSegmentRequest request, CancellationToken ct)
    {
        if (!CanManage(tenantId)) return Forbid();
        if (request.ContactIds is not { Length: >= 1 and <= 100 } || request.ContactIds.Any(id => id == Guid.Empty)) return BadRequest("Select between 1 and 100 segment matches.");
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        using var tx = cn.BeginTransaction(System.Data.IsolationLevel.Serializable);
        var status = await cn.QuerySingleOrDefaultAsync<string>(new CommandDefinition("SELECT Status FROM Comms.Campaign WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND CampaignId=@campaignId AND IsDeleted=0", new { tenantId, campaignId }, tx, cancellationToken: ct));
        if (status is null) return NotFound();
        if (status is not ("Draft" or "Scheduled" or "Paused")) return Conflict("Only draft, scheduled, or paused campaigns can add audience members.");
        var segments = (await cn.QueryAsync<SegmentSource>(new CommandDefinition(SegmentLookup, new { tenantId, campaignId }, tx, cancellationToken: ct))).AsList();
        if (segments.Count != 1 || !segments[0].IsDynamic) return Conflict("Select a uniquely named dynamic segment with supported rules.");
        try
        {
            var (predicate, parameters) = CampaignSegmentRules.Compile(segments[0].Rules);
            var contactIds = request.ContactIds.Distinct().ToArray();
            parameters.AddDynamicParams(new { tenantId, campaignId, renewals = request.Renewals, contactIds, actor = AuthenticatedRequestContext.GetUserId(User) });
            var count = await cn.ExecuteScalarAsync<int>(new CommandDefinition($"""
INSERT Comms.CampaignRecipient(CampaignRecipientId,TenantId,CampaignId,AccountId,ContactId,RetentionCaseId,IsApproved,ApprovedDateUtc,ApprovedByUserId,CreatedByUserId)
SELECT NEWID(),@tenantId,@campaignId,AccountId,ContactId,RetentionCaseId,1,SYSUTCDATETIME(),@actor,@actor
FROM ({SegmentMatches} AND ({predicate}) AND c.ContactId IN @contactIds) matched;
SELECT @@ROWCOUNT;
""", parameters, tx, cancellationToken: ct));
            if (count != contactIds.Length) return Conflict("Segment membership changed. Refresh the review list before approving.");
            tx.Commit();
            return Ok(count);
        }
        catch (ArgumentException ex) { return BadRequest(ex.Message); }
    }

    private sealed record SegmentSource(string Name, string? Rules, bool IsDynamic, string Status);
}