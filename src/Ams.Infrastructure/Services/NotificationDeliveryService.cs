using System.Net;
using System.Net.Mail;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Communications;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Ams.Infrastructure.Services;

public sealed class NotificationDeliveryService(
    ISqlConnectionFactory connectionFactory,
    IDocumentStorageService storage,
    ILogger<NotificationDeliveryService> logger,
    IConfiguration? settings = null) : INotificationDeliveryService
{
    public async Task<Guid> QueueEmailAsync(QueueEmailNotificationRequest request, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        var id = await QueueInTransactionAsync(connection, transaction, request, cancellationToken);
        transaction.Commit();
        return id;
    }

    public static async Task<Guid> QueueInTransactionAsync(System.Data.IDbConnection connection, System.Data.IDbTransaction transaction, QueueEmailNotificationRequest request, CancellationToken cancellationToken)
    {
        Validate(request);
        const string sql = """
DECLARE @NotificationId UNIQUEIDENTIFIER;
SELECT @NotificationId=NotificationId FROM Core.Notification WITH(UPDLOCK,HOLDLOCK)
WHERE TenantId=@TenantId AND ExternalCorrelationId=@ExternalCorrelationId AND IsDeleted=0;
IF @NotificationId IS NULL
BEGIN
    SET @NotificationId=NEWID();
    DECLARE @TemplateId UNIQUEIDENTIFIER=(SELECT TOP(1) TemplateId FROM Core.NotificationTemplate WHERE TemplateCode=@TemplateCode AND IsActive=1 AND IsDeleted=0 AND (TenantId=@TenantId OR TenantId IS NULL) ORDER BY CASE WHEN TenantId=@TenantId THEN 0 ELSE 1 END);
    INSERT Core.Notification(NotificationId,TenantId,RecipientUserId,TemplateId,ChannelCode,RecipientAddress,ReplyToAddress,Subject,Body,IsBodyHtml,EntityName,EntityId,StatusCode,IsRead,Priority,Category,DeliveryProvider,DeliveryStatus,PolicyStatus,SyncStatus,AttemptCount,NextAttemptDateUtc,MaxAttempts,ExternalCorrelationId,LastSyncedDateUtc,CreatedDateUtc,CreatedByUserId,IsDeleted)
    VALUES(@NotificationId,@TenantId,'00000000-0000-0000-0000-000000000000',@TemplateId,N'Email',@RecipientAddress,@ReplyToAddress,@Subject,@Body,@IsBodyHtml,@EntityName,@EntityId,N'Queued',0,@Priority,@Category,N'PLATFORM_SMTP',N'Queued',N'Compliant',N'Synced',0,SYSUTCDATETIME(),5,@ExternalCorrelationId,SYSUTCDATETIME(),SYSUTCDATETIME(),@CreatedByUserId,0);
    INSERT Core.NotificationAuditLog(TenantId,NotificationId,ActionName,Details,CreatedDateUtc,CreatedByUserId,IsDeleted) VALUES(@TenantId,@NotificationId,N'Queued',N'Email queued through Notification Platform.',SYSUTCDATETIME(),@CreatedByUserId,0);
END;
SELECT @NotificationId;
""";
        var notificationId = await connection.ExecuteScalarAsync<Guid>(new CommandDefinition(sql, request, transaction, cancellationToken: cancellationToken));
        foreach (var attachment in request.Attachments)
        {
            const string attachmentSql = """
IF NOT EXISTS(SELECT 1 FROM Core.NotificationAttachment WHERE TenantId=@TenantId AND NotificationId=@NotificationId AND ((DocumentId=@DocumentId AND @DocumentId IS NOT NULL) OR (StorageReference=@StorageReference AND @StorageReference IS NOT NULL)) AND IsDeleted=0)
INSERT Core.NotificationAttachment(NotificationAttachmentId,TenantId,NotificationId,DocumentId,StorageReference,FileName,ContentType,CreatedDateUtc,CreatedByUserId,IsDeleted)
VALUES(NEWID(),@TenantId,@NotificationId,@DocumentId,@StorageReference,@FileName,@ContentType,SYSUTCDATETIME(),@CreatedByUserId,0);
""";
            await connection.ExecuteAsync(new CommandDefinition(attachmentSql, new { request.TenantId, NotificationId = notificationId, attachment.DocumentId, attachment.StorageReference, attachment.FileName, attachment.ContentType, request.CreatedByUserId }, transaction, cancellationToken: cancellationToken));
        }
        return notificationId;
    }

    public async Task<NotificationDeliveryResult> DeliverAsync(Guid tenantId, Guid notificationId, CancellationToken cancellationToken = default)
    {
        using var lockConnection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var resource = $"NotificationDelivery:{tenantId}:{notificationId}";
        var acquired = await lockConnection.ExecuteScalarAsync<int>(new CommandDefinition("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Session',@LockTimeout=0; SELECT @r;", new { resource }, cancellationToken: cancellationToken));
        if (acquired < 0) return new(notificationId, "Processing", null, "Another delivery owns this notification.", false);
        try { return await DeliverCoreAsync(tenantId, notificationId, cancellationToken); }
        finally { await lockConnection.ExecuteAsync(new CommandDefinition("EXEC sys.sp_releaseapplock @Resource=@resource,@LockOwner='Session';", new { resource }, cancellationToken: CancellationToken.None)); }
    }

    private async Task<NotificationDeliveryResult> DeliverCoreAsync(Guid tenantId, Guid notificationId, CancellationToken cancellationToken)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var state = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("SELECT StatusCode FROM Core.Notification WHERE TenantId=@tenantId AND NotificationId=@notificationId AND IsDeleted=0;", new { tenantId, notificationId }, cancellationToken: cancellationToken));
        if (state is not ("Queued" or "Failed" or "Processing")) return new(notificationId, state ?? "NotFound", null, null, false);
        const string claimSql = """
UPDATE Core.Notification WITH(ROWLOCK) SET StatusCode=N'Processing',DeliveryStatus=N'Processing',AttemptCount=AttemptCount+1,LastAttemptDateUtc=SYSUTCDATETIME(),ModifiedDateUtc=SYSUTCDATETIME()
WHERE TenantId=@TenantId AND NotificationId=@NotificationId AND IsDeleted=0 AND StatusCode IN(N'Queued',N'Failed',N'Processing') AND AttemptCount<MaxAttempts
 AND DeliveryStatus<>N'Provider review' AND SentDateUtc IS NULL AND DeliveredDateUtc IS NULL
 AND (StatusCode<>N'Failed' OR NextAttemptDateUtc IS NOT NULL) AND COALESCE(NextAttemptDateUtc,CreatedDateUtc)<=SYSUTCDATETIME();
DECLARE @claimed int=@@ROWCOUNT;
SELECT notification.NotificationId,notification.TenantId,notification.EntityName,notification.EntityId,notification.RecipientAddress,notification.ReplyToAddress,notification.Subject,notification.Body,notification.IsBodyHtml,notification.AttemptCount,notification.MaxAttempts,
       provider.ProviderCode,provider.EndpointReference,provider.SenderAddress,provider.SenderDisplayName,provider.CredentialReference,provider.ConfigurationJson,provider.RetryDelaySeconds
FROM Core.Notification notification
OUTER APPLY(SELECT TOP(1) candidate.* FROM Core.NotificationDeliveryProvider candidate WHERE candidate.ChannelCode=N'Email' AND candidate.IsActive=1 AND candidate.IsDeleted=0 AND (candidate.TenantId=notification.TenantId OR candidate.TenantId IS NULL) ORDER BY CASE WHEN candidate.TenantId=notification.TenantId THEN 0 ELSE 1 END,candidate.ProviderCode) provider
WHERE @claimed=1 AND notification.TenantId=@TenantId AND notification.NotificationId=@NotificationId AND notification.IsDeleted=0;
SELECT attachment.DocumentId,attachment.StorageReference,attachment.FileName,attachment.ContentType,document.StoragePath
FROM Core.NotificationAttachment attachment LEFT JOIN DMS.Document document ON document.TenantId=attachment.TenantId AND document.DocumentId=attachment.DocumentId AND document.IsDeleted=0
WHERE attachment.TenantId=@TenantId AND attachment.NotificationId=@NotificationId AND attachment.IsDeleted=0;
""";
        using var multi = await connection.QueryMultipleAsync(new CommandDefinition(claimSql, new { TenantId = tenantId, NotificationId = notificationId }, cancellationToken: cancellationToken));
        var item = await multi.ReadSingleOrDefaultAsync<DeliveryRow>();
        var attachments = (await multi.ReadAsync<AttachmentRow>()).AsList();
        if (item is null)
        {
            var delivery = await connection.ExecuteScalarAsync<string>(new CommandDefinition("SELECT DeliveryStatus FROM Core.Notification WHERE TenantId=@tenantId AND NotificationId=@notificationId AND IsDeleted=0", new { tenantId, notificationId }, cancellationToken: cancellationToken));
            return new(notificationId, delivery ?? "NotFound", null, "Delivery is not eligible for another attempt.", false);
        }
        if (await CheckCampaignAsync(connection, tenantId, notificationId, cancellationToken) is { } blocked) return blocked;
        if (string.IsNullOrWhiteSpace(item.RecipientAddress))
            return await FailAsync(connection, item, "Notification recipient address is missing.", cancellationToken, retry: false);
        if (string.IsNullOrWhiteSpace(item.EndpointReference) || string.IsNullOrWhiteSpace(item.SenderAddress))
            return await FailAsync(connection, item, "SMTP provider configuration is incomplete.", cancellationToken);

        var acceptedBySmtp = false;
        var submissionStarted = false;
        try
        {
            var endpoint = new Uri(item.EndpointReference);
            if (!string.Equals(endpoint.Scheme, "smtp", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("SMTP endpoint must use smtp://.");
            var configuration = System.Text.Json.JsonSerializer.Deserialize<SmtpConfiguration>(item.ConfigurationJson, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
            using var message = new MailMessage { From = new(item.SenderAddress, item.SenderDisplayName), Subject = item.Subject, Body = item.Body, IsBodyHtml = item.IsBodyHtml };
            await AddCampaignTrackingAsync(connection, item, message, cancellationToken);
            message.To.Add(item.RecipientAddress);
            if (!string.IsNullOrWhiteSpace(item.ReplyToAddress)) message.ReplyToList.Add(item.ReplyToAddress);
            var downloads = new List<DocumentStorageDownloadResult>();
            try
            {
                foreach (var attachment in attachments)
                {
                    var reference = attachment.StorageReference ?? attachment.StoragePath;
                    if (string.IsNullOrWhiteSpace(reference)) continue;
                    var download = await storage.DownloadAsync(reference, cancellationToken) ?? throw new InvalidOperationException($"Notification attachment '{attachment.FileName}' was not found.");
                    downloads.Add(download);
                    message.Attachments.Add(new Attachment(download.Content, attachment.FileName, attachment.ContentType ?? download.ContentType ?? "application/octet-stream"));
                }
                using var client = new SmtpClient(endpoint.Host, endpoint.Port > 0 ? endpoint.Port : 25) { EnableSsl = configuration.EnableSsl, DeliveryMethod = SmtpDeliveryMethod.Network };
                if (!string.IsNullOrWhiteSpace(configuration.Username)) client.Credentials = new NetworkCredential(configuration.Username, ResolveSecret(item.CredentialReference));
                if (await CheckCampaignAsync(connection, tenantId, notificationId, cancellationToken) is { } blockedAtSend) return blockedAtSend;
                if (item.EntityName is "AppointmentReminder" or "ConversationEmail" &&
                    !await EligibleAsync(connection, tenantId, item.EntityName, item.EntityId, item.RecipientAddress, item.Subject, item.Body, notificationId, cancellationToken))
                    return await FailAsync(connection, item, "Source, contact, consent or schedule changed. Delivery blocked.", cancellationToken, retry: false);
                // SMTP has no idempotency key. A crash after this fence requires provider reconciliation.
                var fenced = await connection.ExecuteAsync(new CommandDefinition("UPDATE Core.Notification SET DeliveryStatus=N'Provider review',NextAttemptDateUtc=NULL WHERE TenantId=@tenantId AND NotificationId=@notificationId AND StatusCode=N'Processing' AND DeliveryStatus=N'Processing' AND IsDeleted=0", new { tenantId, notificationId }, cancellationToken: cancellationToken));
                if (fenced != 1) return new(notificationId, "Provider review", null, "Delivery claim changed.", false);
                submissionStarted = true;
                await client.SendMailAsync(message, cancellationToken);
                acceptedBySmtp = true;
                await connection.ExecuteAsync(new CommandDefinition("""
                    UPDATE Core.Notification SET StatusCode=N'Sent',DeliveryStatus=N'Sent',SentDateUtc=SYSUTCDATETIME(),NextAttemptDateUtc=NULL,LeaseOwner=NULL,LeaseExpiresDateUtc=NULL,ErrorMessage=NULL,ModifiedDateUtc=SYSUTCDATETIME() WHERE TenantId=@TenantId AND NotificationId=@NotificationId;
                    UPDATE a SET ReminderStatus=N'Sent',LastReminderSentUtc=n.SentDateUtc FROM Comms.Appointment a JOIN Core.Notification n ON n.EntityId=a.AppointmentId AND n.TenantId=a.TenantId
                    WHERE n.TenantId=@TenantId AND n.NotificationId=@NotificationId AND n.EntityName=N'AppointmentReminder' AND a.ReminderStatus=N'Queued'
                      AND n.ExternalCorrelationId=CONCAT(N'appointment:',a.AppointmentId,N':',CONVERT(char(10),a.ScheduledDate,23),N':',CONVERT(char(5),a.ScheduledTime,108));
                    UPDATE m SET DeliveryStatus=N'Sent',ProviderName=n.DeliveryProvider FROM Comms.ThreadMessage m JOIN Comms.MessageThread t ON t.ThreadId=m.ThreadId
                    JOIN Core.Notification n ON n.EntityId=m.MessageId AND n.TenantId=t.TenantId WHERE n.TenantId=@TenantId AND n.NotificationId=@NotificationId AND n.EntityName=N'ConversationEmail';
                    """, new { TenantId = tenantId, NotificationId = notificationId }, cancellationToken: CancellationToken.None));
            }
            finally
            {
                foreach (var download in downloads) await download.Content.DisposeAsync();
            }
            const string sentSql = """
INSERT Core.NotificationDeliveryAttempt(TenantId,NotificationId,ProviderName,ChannelCode,StatusCode,AttemptDateUtc,CreatedDateUtc,IsDeleted) VALUES(@TenantId,@NotificationId,@ProviderCode,N'Email',N'Sent',SYSUTCDATETIME(),SYSUTCDATETIME(),0);
INSERT Core.NotificationAuditLog(TenantId,NotificationId,ActionName,Details,CreatedDateUtc,IsDeleted) VALUES(@TenantId,@NotificationId,N'Sent',N'Email sent through shared Notification Platform.',SYSUTCDATETIME(),0);
""";
            await connection.ExecuteAsync(new CommandDefinition(sentSql, new { TenantId = tenantId, NotificationId = notificationId, item.ProviderCode }, cancellationToken: cancellationToken));
            await ReconcileCampaignAsync(connection, tenantId, notificationId, cancellationToken);
            return new(notificationId, "Sent", $"smtp:{notificationId}", null, false);
        }
        catch (Exception ex) when (acceptedBySmtp)
        {
            logger.LogError(ex, "SMTP accepted notification {NotificationId}, but delivery bookkeeping did not finish. Check the persisted notification before retrying.", notificationId);
            return new(notificationId, "Sent", $"smtp:{notificationId}", null, false);
        }
        catch (Exception ex) when (submissionStarted)
        {
            logger.LogWarning(ex, "SMTP outcome unknown for {NotificationId}; automatic replay blocked.", notificationId);
            await connection.ExecuteAsync(new CommandDefinition("UPDATE Core.Notification SET StatusCode=N'Failed',ErrorMessage=N'Verify provider acceptance before further delivery.',LeaseOwner=NULL,LeaseExpiresDateUtc=NULL WHERE TenantId=@tenantId AND NotificationId=@notificationId AND DeliveryStatus=N'Provider review'", new { tenantId, notificationId }, cancellationToken: CancellationToken.None));
            return new(notificationId, "Provider review", null, "SMTP outcome requires review.", false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Notification delivery failed for {NotificationId}: {Message}", notificationId, ex.Message);
            return await FailAsync(connection, item, ex.Message, cancellationToken);
        }
    }

    public async Task<int> ProcessQueuedAsync(string leaseOwner, int batchSize, TimeSpan leaseDuration, CancellationToken cancellationToken = default)
    {
        const string sql = """
;WITH candidates AS
(
    SELECT TOP(@BatchSize) * FROM Core.Notification WITH(UPDLOCK,READPAST,ROWLOCK)
    WHERE ChannelCode=N'Email' AND DeliveryProvider=N'PLATFORM_SMTP' AND NULLIF(LTRIM(RTRIM(RecipientAddress)),N'') IS NOT NULL
      AND ExternalCorrelationId IS NOT NULL AND IsDeleted=0 AND StatusCode IN(N'Queued',N'Failed',N'Processing') AND AttemptCount<MaxAttempts
      AND DeliveryStatus<>N'Provider review' AND SentDateUtc IS NULL AND DeliveredDateUtc IS NULL
      AND (StatusCode<>N'Failed' OR NextAttemptDateUtc IS NOT NULL)
      AND COALESCE(NextAttemptDateUtc,CreatedDateUtc)<=SYSUTCDATETIME()
      AND (LeaseExpiresDateUtc IS NULL OR LeaseExpiresDateUtc<SYSUTCDATETIME())
    ORDER BY COALESCE(NextAttemptDateUtc,CreatedDateUtc),CreatedDateUtc
)
UPDATE candidates SET StatusCode=N'Processing',DeliveryStatus=N'Processing',LeaseOwner=@LeaseOwner,LeaseExpiresDateUtc=DATEADD(second,@LeaseSeconds,SYSUTCDATETIME()),ModifiedDateUtc=SYSUTCDATETIME()
OUTPUT inserted.TenantId,inserted.NotificationId;
""";
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var items = (await connection.QueryAsync<QueueRow>(new CommandDefinition(sql, new { BatchSize = Math.Clamp(batchSize, 1, 100), LeaseOwner = leaseOwner, LeaseSeconds = (int)leaseDuration.TotalSeconds }, cancellationToken: cancellationToken))).AsList();
        foreach (var item in items) await DeliverAsync(item.TenantId, item.NotificationId, cancellationToken);
        return items.Count;
    }

    private async Task AddCampaignTrackingAsync(System.Data.IDbConnection connection, DeliveryRow item, MailMessage message, CancellationToken ct)
    {
        if (message.IsBodyHtml || !Uri.TryCreate(settings?["CampaignTracking:PublicApiBaseUrl"], UriKind.Absolute, out var root)
            || root.Scheme != Uri.UriSchemeHttps || root.UserInfo.Length != 0 || root.Query.Length != 0 || root.Fragment.Length != 0) return;

        var source = await connection.QuerySingleOrDefaultAsync<TrackingSource>(new CommandDefinition("""
SELECT r.CampaignRecipientId,c.LandingPageUrl
FROM Core.Notification n
JOIN Comms.CampaignRecipientEligibility r ON r.TenantId=n.TenantId AND r.NotificationId=n.NotificationId AND r.ConsentEligible=1
JOIN Comms.Campaign c ON c.TenantId=r.TenantId AND c.CampaignId=r.CampaignId AND c.IsDeleted=0
WHERE n.TenantId=@TenantId AND n.NotificationId=@NotificationId AND n.EntityName=N'Campaign' AND n.IsDeleted=0
AND EXISTS (SELECT 1 FROM Client.AccountCommunicationPreference p WHERE p.TenantId=r.TenantId AND p.AccountId=r.AccountId AND p.ContactId=r.ContactId AND p.ChannelCode=N'EMAIL' AND p.CommunicationPurposeCode=N'CAMPAIGN_TRACKING' AND p.PreferenceStatusCode=N'OPTED_IN' AND p.ConsentDateUtc IS NOT NULL AND p.IsDeleted=0)
AND NOT EXISTS (SELECT 1 FROM Client.AccountCommunicationPreference p WHERE p.TenantId=r.TenantId AND p.AccountId=r.AccountId AND (p.ContactId=r.ContactId OR p.ContactId IS NULL) AND p.ChannelCode=N'EMAIL' AND p.CommunicationPurposeCode=N'CAMPAIGN_TRACKING' AND p.PreferenceStatusCode=N'OPTED_OUT' AND p.IsDeleted=0);
""", new { item.TenantId, item.NotificationId }, cancellationToken: ct));
        if (source is null) return;
        string? destination = null;
        var allowedHosts = settings?.GetSection("CampaignTracking:AllowedDestinationHosts").GetChildren().Select(x => x.Value) ?? [];
        if (Uri.TryCreate(source.LandingPageUrl, UriKind.Absolute, out var target) && target.Scheme == Uri.UriSchemeHttps
            && target.UserInfo.Length == 0 && target.IsDefaultPort && target.AbsoluteUri.Length <= 2048
            && allowedHosts.Contains(target.IdnHost, StringComparer.OrdinalIgnoreCase)) destination = target.AbsoluteUri;

        var tracked = await connection.QuerySingleAsync<TrackingLink>(new CommandDefinition("""
SET XACT_ABORT ON; BEGIN TRAN;
IF NOT EXISTS(SELECT 1 FROM Comms.CampaignTracking WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND CampaignRecipientId=@CampaignRecipientId AND IsDeleted=0)
 INSERT Comms.CampaignTracking(CampaignTrackingId,TenantId,CampaignRecipientId,Destination) VALUES(NEWID(),@TenantId,@CampaignRecipientId,@destination);
SELECT CampaignTrackingId,Destination FROM Comms.CampaignTracking WHERE TenantId=@TenantId AND CampaignRecipientId=@CampaignRecipientId AND IsDeleted=0;
COMMIT;
""", new { item.TenantId, source.CampaignRecipientId, destination }, cancellationToken: ct));
        var trackingUrl = $"{root.AbsoluteUri.TrimEnd('/')}/api/campaign-tracking/{tracked.CampaignTrackingId:D}";
        var plain = message.Body;
        var body = WebUtility.HtmlEncode(plain).Replace("\n", "<br>");
        if (tracked.Destination is not null)
        {
            body += $"<p><a href=\"{WebUtility.HtmlEncode(trackingUrl + "/click")}\">View campaign details</a></p>";
            plain += $"\r\n\r\nView campaign details: {trackingUrl}/click";
        }
        body += $"<img src=\"{WebUtility.HtmlEncode(trackingUrl + "/open.gif")}\" width=\"1\" height=\"1\" alt=\"\">";
        message.Body = string.Empty;
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(plain, System.Text.Encoding.UTF8, "text/plain"));
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(body, System.Text.Encoding.UTF8, "text/html"));
    }

    public const string FutureSchedule = """
        (e.EntityName<>N'AppointmentReminder' OR EXISTS (
          SELECT 1 FROM Comms.Appointment ap JOIN Core.Tenant t ON t.TenantId=ap.TenantId
          LEFT JOIN Master.TimeZone tz ON tz.TimeZoneId=t.DefaultTimeZoneId AND tz.IsActive=1
          JOIN sys.time_zone_info z ON z.name=COALESCE(NULLIF(TRIM(t.TimeZoneId),''),tz.TimeZoneName)
          WHERE ap.AppointmentId=e.EntityId AND ap.TenantId=e.TenantId AND
          DATEADD(minute,DATEDIFF(minute,CAST('00:00' AS time),CAST(ap.ScheduledTime AS time)),CONVERT(datetime2,CONVERT(date,ap.ScheduledDate))) AT TIME ZONE z.name > SYSDATETIMEOFFSET()))
        """;

    private static Task<bool> EligibleAsync(System.Data.IDbConnection connection, Guid tenantId, string entityName, Guid? entityId, string recipient, string subject, string body, Guid notificationId, CancellationToken ct)
        => connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CAST(1 AS bit) FROM Comms.EligibleEmail e JOIN Core.Notification n ON n.TenantId=e.TenantId AND n.ExternalCorrelationId=e.Correlation
            WHERE e.TenantId=@tenantId AND e.EntityName=@entityName AND e.EntityId=@entityId AND e.RecipientAddress=@recipient AND e.Subject=@subject AND e.Body=@body
              AND n.NotificationId=@notificationId AND n.IsDeleted=0 AND
            """ + " " + FutureSchedule, new { tenantId, entityName, entityId, recipient, subject, body, notificationId }, cancellationToken: ct));

    private static async Task<NotificationDeliveryResult?> CheckCampaignAsync(System.Data.IDbConnection connection, Guid tenantId, Guid notificationId, CancellationToken ct)
    {
        var isCampaign = await connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT CAST(CASE WHEN EntityName=N'Campaign' THEN 1 ELSE 0 END AS BIT) FROM Core.Notification WHERE TenantId=@tenantId AND NotificationId=@notificationId", new { tenantId, notificationId }, cancellationToken: ct));
        if (!isCampaign) return null;
        const string sql = """
SELECT CASE WHEN c.CampaignId IS NULL OR c.IsDeleted=1 OR e.CampaignRecipientId IS NULL OR e.ConsentEligible=0 OR e.Email<>n.RecipientAddress OR c.Status NOT IN(N'Active',N'Paused') OR c.EndDate<SYSUTCDATETIME() THEN N'Cancelled'
 WHEN c.Status=N'Paused' OR e.WithinContactHours=0 OR e.RecentlyContacted=1 OR c.ScheduledDateUtc>SYSUTCDATETIME() THEN N'Queued' ELSE N'Ready' END
FROM Core.Notification n
LEFT JOIN Comms.Campaign c ON c.TenantId=n.TenantId AND c.CampaignId=n.EntityId
LEFT JOIN Comms.CampaignRecipientEligibility e ON e.TenantId=n.TenantId AND e.NotificationId=n.NotificationId
WHERE n.TenantId=@tenantId AND n.NotificationId=@notificationId;
""";
        var state = await connection.ExecuteScalarAsync<string>(new CommandDefinition(sql, new { tenantId, notificationId }, cancellationToken: ct));
        if (state == "Ready") return null;
        var message = state == "Queued" ? "Campaign paused, outside contact hours or recently contacted; deferred." : "Campaign membership, contact address or consent is no longer eligible.";
        await connection.ExecuteAsync(new CommandDefinition("UPDATE Core.Notification SET StatusCode=@state,DeliveryStatus=@state,AttemptCount=CASE WHEN AttemptCount>0 THEN AttemptCount-1 ELSE 0 END,NextAttemptDateUtc=CASE WHEN @state=N'Queued' THEN DATEADD(minute,15,SYSUTCDATETIME()) ELSE NULL END,LeaseOwner=NULL,LeaseExpiresDateUtc=NULL,ErrorMessage=@message,ModifiedDateUtc=SYSUTCDATETIME() WHERE TenantId=@tenantId AND NotificationId=@notificationId", new { tenantId, notificationId, state, message }, cancellationToken: ct));
        return new(notificationId, state ?? "Cancelled", null, message, state == "Queued");
    }

    private static Task ReconcileCampaignAsync(System.Data.IDbConnection connection, Guid tenantId, Guid notificationId, CancellationToken ct)
        => connection.ExecuteAsync(new CommandDefinition("""
UPDATE c SET Reached=(SELECT COUNT(*) FROM Core.Notification sent WHERE sent.TenantId=c.TenantId AND sent.EntityName=N'Campaign' AND sent.EntityId=c.CampaignId AND sent.StatusCode=N'Sent' AND sent.IsDeleted=0),ModifiedDateUtc=SYSUTCDATETIME()
FROM Comms.Campaign c JOIN Core.Notification n ON n.TenantId=c.TenantId AND n.EntityId=c.CampaignId AND n.EntityName=N'Campaign'
WHERE n.TenantId=@tenantId AND n.NotificationId=@notificationId;
""", new { tenantId, notificationId }, cancellationToken: ct));

    private static void Validate(QueueEmailNotificationRequest request)
    {
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.RecipientAddress) || string.IsNullOrWhiteSpace(request.Subject) || string.IsNullOrWhiteSpace(request.Body) || string.IsNullOrWhiteSpace(request.ExternalCorrelationId))
            throw new ArgumentException("Tenant, recipient, subject, body, and correlation id are required.");
    }

    private static string? ResolveSecret(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        if (!reference.StartsWith("env://", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("SMTP credentials must use env://VARIABLE_NAME or anonymous delivery.");
        var variable = reference["env://".Length..].Trim();
        var secret = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(secret)) throw new InvalidOperationException($"SMTP credential environment variable '{variable}' is not configured.");
        return secret;
    }

    private static async Task<NotificationDeliveryResult> FailAsync(System.Data.IDbConnection connection, DeliveryRow item, string error, CancellationToken cancellationToken, bool? retry = null)
    {
        var shouldRetry = retry ?? item.AttemptCount < item.MaxAttempts;
        const string sql = """
UPDATE Core.Notification SET StatusCode=N'Failed',DeliveryStatus=N'Failed',ErrorMessage=@ErrorMessage,NextAttemptDateUtc=CASE WHEN @Retry=1 THEN DATEADD(second,@RetryDelaySeconds,SYSUTCDATETIME()) ELSE NULL END,LeaseOwner=NULL,LeaseExpiresDateUtc=NULL,ModifiedDateUtc=SYSUTCDATETIME() WHERE TenantId=@TenantId AND NotificationId=@NotificationId;
UPDATE a SET ReminderStatus=CASE WHEN @Retry=1 THEN N'Queued' ELSE N'Failed' END FROM Comms.Appointment a JOIN Core.Notification n ON n.TenantId=a.TenantId AND n.EntityId=a.AppointmentId
WHERE n.TenantId=@TenantId AND n.NotificationId=@NotificationId AND n.EntityName=N'AppointmentReminder' AND a.ReminderStatus='Queued'
AND n.ExternalCorrelationId=CONCAT(N'appointment:',a.AppointmentId,N':',CONVERT(char(10),a.ScheduledDate,23),N':',CONVERT(char(5),a.ScheduledTime,108));
INSERT Core.NotificationDeliveryAttempt(TenantId,NotificationId,ProviderName,ChannelCode,StatusCode,AttemptDateUtc,ErrorMessage,CreatedDateUtc,IsDeleted) VALUES(@TenantId,@NotificationId,COALESCE(@ProviderCode,N'UNCONFIGURED'),N'Email',N'Failed',SYSUTCDATETIME(),@ErrorMessage,SYSUTCDATETIME(),0);
""";
        await connection.ExecuteAsync(new CommandDefinition(sql, new { item.TenantId, item.NotificationId, ErrorMessage = error[..Math.Min(error.Length, 1000)], Retry = shouldRetry, item.RetryDelaySeconds, item.ProviderCode }, cancellationToken: cancellationToken));
        return new(item.NotificationId, "Failed", null, error, shouldRetry);
    }

    private sealed record QueueRow(Guid TenantId, Guid NotificationId);
    private sealed record TrackingSource(Guid CampaignRecipientId, string? LandingPageUrl);
    private sealed record TrackingLink(Guid CampaignTrackingId, string? Destination);
    private sealed record AttachmentRow(Guid? DocumentId, string? StorageReference, string FileName, string? ContentType, string? StoragePath);
    private sealed record DeliveryRow(Guid NotificationId, Guid TenantId, string? EntityName, Guid? EntityId, string? RecipientAddress, string? ReplyToAddress, string Subject, string Body, bool IsBodyHtml, int AttemptCount, int MaxAttempts, string? ProviderCode, string? EndpointReference, string? SenderAddress, string? SenderDisplayName, string? CredentialReference, string ConfigurationJson, int RetryDelaySeconds);
    private sealed class SmtpConfiguration { public string? Username { get; set; } public bool EnableSsl { get; set; } = true; }
}
