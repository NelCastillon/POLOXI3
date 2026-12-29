using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Communications;
using Dapper;

namespace Ams.Worker.Certificates;

public sealed class CertificateDeliveryWorkerService(IServiceScopeFactory scopes, ILogger<CertificateDeliveryWorkerService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var factory = scope.ServiceProvider.GetRequiredService<ISqlConnectionFactory>();
                using var connection = await factory.CreateOpenConnectionAsync(stoppingToken);
                var rows = await connection.QueryAsync<Delivery>(new CommandDefinition("SELECT TOP(25) CertificateDeliveryId,TenantId FROM Policy.CertificateDelivery WHERE IsDeleted=0 AND StatusCode IN(N'Queued',N'Processing') ORDER BY QueuedDateUtc;", cancellationToken: stoppingToken));
                foreach (var row in rows) await ProcessAsync(scope.ServiceProvider, row, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Certificate delivery poll failed: {Message}", ex.Message); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ProcessAsync(IServiceProvider services, Delivery candidate, CancellationToken cancellationToken)
    {
        var factory = services.GetRequiredService<ISqlConnectionFactory>();
        using var connection = await factory.CreateOpenConnectionAsync(cancellationToken);
        var resource = $"CertificateDelivery:{candidate.TenantId}:{candidate.CertificateDeliveryId}";
        var locked = await connection.ExecuteScalarAsync<int>(new CommandDefinition("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Session',@LockTimeout=0; SELECT @r;", new { resource }, cancellationToken: cancellationToken));
        if (locked < 0) return;
        try
        {
            var row = await connection.QuerySingleOrDefaultAsync<Delivery>(new CommandDefinition("""
SELECT d.*,v.RenderedContent,v.ContentType,c.CertificateNumber,c.PolicyNumber
FROM Policy.CertificateDelivery d
JOIN Policy.PolicyCertificate c ON c.TenantId=d.TenantId AND c.CertificateId=d.CertificateId AND c.IsDeleted=0
LEFT JOIN DMS.GeneratedDocumentVersion v ON v.TenantId=d.TenantId AND v.GeneratedDocumentVersionId=d.GeneratedDocumentVersionId AND v.IsDeleted=0
LEFT JOIN DMS.GeneratedDocument g ON g.TenantId=v.TenantId AND g.GeneratedDocumentId=v.GeneratedDocumentId AND g.EntityTypeCode=N'PolicyCertificate' AND g.EntityId=d.CertificateId AND g.IsDeleted=0
WHERE d.TenantId=@TenantId AND d.CertificateDeliveryId=@CertificateDeliveryId AND d.IsDeleted=0 AND d.StatusCode IN(N'Queued',N'Processing') AND (v.GeneratedDocumentVersionId IS NULL OR g.GeneratedDocumentId IS NOT NULL)
AND NOT EXISTS(SELECT 1 FROM Core.Notification n WHERE n.TenantId=d.TenantId AND n.ExternalCorrelationId=CONCAT(N'CertificateDelivery:',CONVERT(NVARCHAR(36),d.CertificateDeliveryId)) AND n.IsDeleted=0 AND n.NextAttemptDateUtc>SYSUTCDATETIME());
""", candidate, cancellationToken: cancellationToken));
            if (row is null) return;
            if (!string.Equals(row.DeliveryMethodCode, "Email", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("This delivery method requires a manual or configured channel processor; it has not been sent.");
            if (row.RenderedContent is null || row.ContentType != "application/pdf") throw new InvalidOperationException("Generate a PDF certificate version before delivery.");
            var storage = services.GetRequiredService<IDocumentStorageService>();
            var notifications = services.GetRequiredService<INotificationDeliveryService>();
            var correlation = $"CertificateDelivery:{row.CertificateDeliveryId}";
            var notificationId = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("SELECT NotificationId FROM Core.Notification WHERE TenantId=@TenantId AND ExternalCorrelationId=@correlation AND IsDeleted=0;", new { row.TenantId, correlation }, cancellationToken: cancellationToken));
            if (!notificationId.HasValue)
            {
                using var content = new MemoryStream(row.RenderedContent, false);
                var uploaded = await storage.UploadAsync(new() { TenantId = row.TenantId, FileName = $"certificate-{row.CertificateDeliveryId}.pdf", ContentType = "application/pdf", Content = content }, cancellationToken);
                notificationId = await notifications.QueueEmailAsync(new QueueEmailNotificationRequest(row.TenantId, row.RecipientAddress, null, $"Certificate {row.CertificateNumber}", $"Please find the certificate for policy {row.PolicyNumber} attached.", false, "CertificateDelivery", "PolicyCertificate", row.CertificateId, correlation, "Normal", "Certificate", row.CreatedByUserId, [new(null, uploaded.StoragePath, $"certificate-{row.CertificateDeliveryId}.pdf", "application/pdf")]), cancellationToken);
            }
            await connection.ExecuteAsync(new CommandDefinition("UPDATE Policy.CertificateDelivery SET StatusCode=N'Processing',ModifiedDateUtc=SYSUTCDATETIME() WHERE TenantId=@TenantId AND CertificateDeliveryId=@CertificateDeliveryId AND IsDeleted=0;", row, cancellationToken: cancellationToken));
            var result = await notifications.DeliverAsync(row.TenantId, notificationId.Value, cancellationToken);
            var sent = result.StatusCode == "Sent";
            var failed = !sent && !result.RetryScheduled && result.StatusCode != "Processing";
            await connection.ExecuteAsync(new CommandDefinition("""
UPDATE Policy.CertificateDelivery SET StatusCode=@status,ProviderMessageId=@providerId,
SentDateUtc=CASE WHEN @sent=1 THEN SYSUTCDATETIME() ELSE SentDateUtc END,
FailedDateUtc=CASE WHEN @failed=1 THEN SYSUTCDATETIME() ELSE NULL END,FailureReason=@error,
AttemptCount=(SELECT AttemptCount FROM Core.Notification WHERE TenantId=@TenantId AND NotificationId=@notificationId),ModifiedDateUtc=SYSUTCDATETIME()
WHERE TenantId=@TenantId AND CertificateDeliveryId=@CertificateDeliveryId AND IsDeleted=0;
IF @sent=1 OR @failed=1
INSERT Policy.CertificateAuditEvent(CertificateAuditEventId,TenantId,CertificateId,EventTypeCode,EventDescription,NewValueJson,CreatedDateUtc)
SELECT NEWID(),@TenantId,CertificateId,CASE WHEN @sent=1 THEN N'DeliverySent' ELSE N'DeliveryFailed' END,
CASE WHEN @sent=1 THEN N'Notification provider accepted the certificate email; recipient delivery is not confirmed.' ELSE N'Certificate notification delivery failed.' END,
JSON_OBJECT(N'NotificationId':@notificationId,N'ProviderMessageId':@providerId,N'Error':@error),SYSUTCDATETIME()
FROM Policy.CertificateDelivery WHERE TenantId=@TenantId AND CertificateDeliveryId=@CertificateDeliveryId AND IsDeleted=0;
""", new { row.TenantId, row.CertificateDeliveryId, status = sent ? "Sent" : failed ? "Failed" : "Processing", providerId = result.ExternalDeliveryId, sent, failed, error = result.ErrorMessage, notificationId }, cancellationToken: cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Certificate {DeliveryId} delivery failed: {Message}", candidate.CertificateDeliveryId, ex.Message);
            await connection.ExecuteAsync(new CommandDefinition("UPDATE Policy.CertificateDelivery SET StatusCode=N'Failed',FailedDateUtc=SYSUTCDATETIME(),FailureReason=@message,ModifiedDateUtc=SYSUTCDATETIME() WHERE TenantId=@TenantId AND CertificateDeliveryId=@CertificateDeliveryId AND IsDeleted=0;", new { candidate.TenantId, candidate.CertificateDeliveryId, message = ex.Message[..Math.Min(ex.Message.Length, 2000)] }, cancellationToken: cancellationToken));
        }
        finally { await connection.ExecuteAsync(new CommandDefinition("EXEC sys.sp_releaseapplock @Resource=@resource,@LockOwner='Session';", new { resource }, cancellationToken: CancellationToken.None)); }
    }

    private sealed class Delivery
    {
        public Guid CertificateDeliveryId { get; set; }
        public Guid TenantId { get; set; }
        public Guid CertificateId { get; set; }
        public string DeliveryMethodCode { get; set; } = string.Empty;
        public string RecipientAddress { get; set; } = string.Empty;
        public string CertificateNumber { get; set; } = string.Empty;
        public string PolicyNumber { get; set; } = string.Empty;
        public string? ContentType { get; set; }
        public byte[]? RenderedContent { get; set; }
        public Guid? CreatedByUserId { get; set; }
    }
}
