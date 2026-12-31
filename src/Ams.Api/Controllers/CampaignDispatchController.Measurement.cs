using Ams.Api.Security;
using Ams.Application.Common.Dtos;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace Ams.Api.Controllers;

public sealed partial class CampaignDispatchController
{
    private const string AttributablePolicies = """
FROM Comms.CampaignRecipient r
JOIN Client.Contact c ON c.TenantId=r.TenantId AND c.ContactId=r.ContactId AND c.IsDeleted=0
JOIN Client.Account a ON a.TenantId=r.TenantId AND a.AccountId=r.AccountId AND a.IsDeleted=0
JOIN Comms.Campaign campaign ON campaign.TenantId=r.TenantId AND campaign.CampaignId=r.CampaignId AND campaign.IsDeleted=0
JOIN Core.Notification n ON n.TenantId=r.TenantId AND n.NotificationId=r.NotificationId AND n.StatusCode=N'Sent' AND n.IsDeleted=0
JOIN Submissions.BoundPolicy p ON p.TenantId=r.TenantId AND p.AccountId=r.AccountId AND p.CreatedDateUtc>=n.SentDateUtc AND p.IsDeleted=0
WHERE r.TenantId=@tenantId AND r.CampaignId=@campaignId AND r.IsDeleted=0
AND NOT EXISTS(SELECT 1 FROM Comms.CampaignPolicyAttribution t WHERE t.TenantId=r.TenantId AND t.PolicyId=p.PolicyId AND t.IsDeleted=0)
""";

    [HttpGet("measurement")]
    public async Task<IActionResult> GetMeasurement(Guid campaignId, [FromQuery] Guid tenantId, CancellationToken ct)
    {
        if (!CanManage(tenantId)) return Forbid();
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        using var result = await cn.QueryMultipleAsync(new CommandDefinition("""
SELECT (SELECT COUNT(*) FROM Comms.CampaignPolicyAttribution a JOIN Comms.CampaignRecipient r ON r.TenantId=a.TenantId AND r.CampaignRecipientId=a.CampaignRecipientId AND r.IsDeleted=0 WHERE a.TenantId=c.TenantId AND r.CampaignId=c.CampaignId AND a.IsDeleted=0) AttributedPolicies,
       counts.TrackedRecipients,counts.EstimatedOpens,counts.UniqueClicks
FROM Comms.Campaign c CROSS APPLY (
    SELECT COUNT(*) TrackedRecipients,COUNT(t.FirstOpenDateUtc) EstimatedOpens,COUNT(t.FirstClickDateUtc) UniqueClicks
    FROM Comms.CampaignTracking t JOIN Comms.CampaignRecipient r ON r.TenantId=t.TenantId AND r.CampaignRecipientId=t.CampaignRecipientId AND r.IsDeleted=0
    JOIN Core.Notification n ON n.TenantId=r.TenantId AND n.NotificationId=r.NotificationId AND n.StatusCode=N'Sent' AND n.IsDeleted=0
    WHERE t.TenantId=c.TenantId AND r.CampaignId=c.CampaignId AND t.IsDeleted=0
) counts
WHERE c.TenantId=@tenantId AND c.CampaignId=@campaignId AND c.IsDeleted=0;
SELECT e.CurrencyCode,SUM(m.MatchedAmount) Amount
FROM Comms.CampaignPolicyAttribution a
JOIN Comms.CampaignRecipient r ON r.TenantId=a.TenantId AND r.CampaignRecipientId=a.CampaignRecipientId AND r.IsDeleted=0
JOIN Submissions.BoundPolicy p ON p.TenantId=a.TenantId AND p.PolicyId=a.PolicyId AND p.IsDeleted=0
JOIN Commission.CommissionExpectedReceivable e ON e.TenantId=a.TenantId AND e.PolicyId=a.PolicyId AND e.IsDeleted=0
JOIN Commission.CommissionReconciliationMatch m ON m.TenantId=e.TenantId AND m.CommissionExpectedReceivableId=e.CommissionExpectedReceivableId AND m.IsDeleted=0 AND m.StatusCode=N'Approved'
JOIN Commission.CarrierCommissionStatementLine l ON l.TenantId=m.TenantId AND l.CarrierCommissionStatementLineId=m.CarrierCommissionStatementLineId AND l.IsDeleted=0
JOIN Commission.CarrierCommissionStatement s ON s.TenantId=l.TenantId AND s.CarrierCommissionStatementId=l.CarrierCommissionStatementId AND s.IsDeleted=0
WHERE a.TenantId=@tenantId AND r.CampaignId=@campaignId AND a.IsDeleted=0 AND m.ApprovedDateUtc>=p.CreatedDateUtc
GROUP BY e.CurrencyCode ORDER BY e.CurrencyCode;
""", new { tenantId, campaignId }, cancellationToken: ct));
        var measurement = await result.ReadSingleOrDefaultAsync<CampaignMeasurementDto>();
        if (measurement is null) return NotFound();
        measurement.Commission = (await result.ReadAsync<CampaignCommissionDto>()).AsList();
        return Ok(measurement);
    }

    [HttpGet("policy-attribution-candidates")]
    public async Task<IActionResult> GetPolicyCandidates(Guid campaignId, [FromQuery] Guid tenantId, [FromQuery] string? search, CancellationToken ct)
    {
        if (!CanManage(tenantId)) return Forbid();
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        var sql = "SELECT TOP(100) p.PolicyId,p.PolicyNumber,r.CampaignRecipientId,CONCAT(c.FirstName,N' ',c.LastName) ContactName,a.AccountName " + AttributablePolicies
            + " AND (@search IS NULL OR p.PolicyNumber LIKE N'%'+@search+N'%') ORDER BY p.PolicyNumber,r.CampaignRecipientId;";
        return Ok(await cn.QueryAsync<CampaignPolicyCandidateDto>(new CommandDefinition(sql, new { tenantId, campaignId, search }, cancellationToken: ct)));
    }

    [HttpPost("policy-attributions")]
    public async Task<IActionResult> AttributePolicy(Guid campaignId, [FromQuery] Guid tenantId, CampaignPolicyAttributionRequest request, CancellationToken ct)
    {
        if (!CanManage(tenantId)) return Forbid();
        if (request.PolicyId == Guid.Empty || request.CampaignRecipientId == Guid.Empty || string.IsNullOrWhiteSpace(request.Evidence) || request.Evidence.Length > 500)
            return BadRequest("Select a policy and recipient, and document the attribution evidence (up to 500 characters).");
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        var sql = "INSERT Comms.CampaignPolicyAttribution(CampaignPolicyAttributionId,TenantId,CampaignRecipientId,PolicyId,Evidence,CreatedByUserId) "
            + "SELECT NEWID(),@tenantId,r.CampaignRecipientId,p.PolicyId,@evidence,@actor " + AttributablePolicies
            + " AND p.PolicyId=@PolicyId AND r.CampaignRecipientId=@CampaignRecipientId;";
        try
        {
            var count = await cn.ExecuteAsync(new CommandDefinition(sql, new { tenantId, campaignId, request.PolicyId, request.CampaignRecipientId, evidence = request.Evidence.Trim(), actor = AuthenticatedRequestContext.GetUserId(User) }, cancellationToken: ct));
            return count == 1 ? NoContent() : Conflict("The policy is already attributed or does not belong to this recipient’s account after the send.");
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627) { return Conflict("This policy already has a campaign attribution."); }
    }
}