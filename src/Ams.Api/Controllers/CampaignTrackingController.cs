using Ams.Application.Abstractions.Persistence;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Ams.Api.Controllers;

[ApiController, AllowAnonymous, EnableRateLimiting("CampaignTracking"), Route("api/campaign-tracking")]
public sealed class CampaignTrackingController(ISqlConnectionFactory factory, IConfiguration settings) : ControllerBase
{
    private static readonly byte[] Pixel = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");

    [HttpGet("{token:guid}/open.gif")]
    public async Task<IActionResult> Open(Guid token, CancellationToken ct)
    {
        await RecordAsync(token, false, ct);
        return File(Pixel, "image/gif");
    }

    [HttpGet("{token:guid}/click")]
    public async Task<IActionResult> Click(Guid token, CancellationToken ct)
    {
        var destination = await RecordAsync(token, true, ct);
        var allowedHosts = settings.GetSection("CampaignTracking:AllowedDestinationHosts").GetChildren().Select(x => x.Value);
        return Uri.TryCreate(destination, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps && url.UserInfo.Length == 0
            && url.IsDefaultPort && allowedHosts.Contains(url.IdnHost, StringComparer.OrdinalIgnoreCase)
            ? Redirect(url.AbsoluteUri) : NotFound();
    }

    private async Task<string?> RecordAsync(Guid token, bool click, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        return await cn.ExecuteScalarAsync<string?>(new CommandDefinition("""
UPDATE t SET FirstOpenDateUtc=CASE WHEN @click=0 THEN SYSUTCDATETIME() ELSE t.FirstOpenDateUtc END,
 FirstClickDateUtc=CASE WHEN @click=1 THEN SYSUTCDATETIME() ELSE t.FirstClickDateUtc END,
 ModifiedDateUtc=SYSUTCDATETIME()
FROM Comms.CampaignTracking t
JOIN Comms.CampaignRecipientEligibility e ON e.TenantId=t.TenantId AND e.CampaignRecipientId=t.CampaignRecipientId
JOIN Core.Notification n ON n.TenantId=e.TenantId AND n.NotificationId=e.NotificationId AND n.IsDeleted=0 AND n.StatusCode=N'Sent'
WHERE t.CampaignTrackingId=@token AND t.IsDeleted=0 AND e.ConsentEligible=1
AND ((@click=0 AND t.FirstOpenDateUtc IS NULL) OR (@click=1 AND t.Destination IS NOT NULL AND t.FirstClickDateUtc IS NULL))
AND EXISTS (SELECT 1 FROM Client.AccountCommunicationPreference p WHERE p.TenantId=e.TenantId AND p.AccountId=e.AccountId AND p.ContactId=e.ContactId AND p.ChannelCode=N'EMAIL' AND p.CommunicationPurposeCode=N'CAMPAIGN_TRACKING' AND p.PreferenceStatusCode=N'OPTED_IN' AND p.ConsentDateUtc IS NOT NULL AND p.IsDeleted=0)
AND NOT EXISTS (SELECT 1 FROM Client.AccountCommunicationPreference p WHERE p.TenantId=e.TenantId AND p.AccountId=e.AccountId AND (p.ContactId=e.ContactId OR p.ContactId IS NULL) AND p.ChannelCode=N'EMAIL' AND p.CommunicationPurposeCode=N'CAMPAIGN_TRACKING' AND p.PreferenceStatusCode=N'OPTED_OUT' AND p.IsDeleted=0);
SELECT t.Destination FROM Comms.CampaignTracking t
JOIN Comms.CampaignRecipient r ON r.TenantId=t.TenantId AND r.CampaignRecipientId=t.CampaignRecipientId AND r.IsDeleted=0
JOIN Core.Notification n ON n.TenantId=r.TenantId AND n.NotificationId=r.NotificationId AND n.StatusCode=N'Sent' AND n.IsDeleted=0
WHERE @click=1 AND t.CampaignTrackingId=@token AND t.IsDeleted=0;
""", new { token, click }, cancellationToken: ct));
    }
}