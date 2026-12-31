using Ams.Api.Security;
using Ams.Application.Abstractions.Persistence;
using Ams.Infrastructure.Services;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController, Authorize, Route("api/communications")]
public sealed class CommunicationEmailController(ISqlConnectionFactory factory) : ControllerBase
{
    [HttpPost("appointments/{id:guid}/reminder")]
    public Task<IActionResult> Reminder(Guid id, [FromQuery] Guid tenantId, CancellationToken ct)
        => Queue(id, tenantId, "AppointmentReminder", ct);

    [HttpPost("messages/{id:guid}/email")]
    public Task<IActionResult> Email(Guid id, CancellationToken ct)
        => Queue(id, AuthenticatedRequestContext.GetTenantId(User) ?? Guid.Empty, "ConversationEmail", ct);

    private async Task<IActionResult> Queue(Guid id, Guid tenantId, string kind, CancellationToken ct)
    {
        if (tenantId == Guid.Empty || AuthenticatedRequestContext.GetTenantId(User) != tenantId ||
            AuthenticatedRequestContext.GetUserId(User) is not Guid actor || !AuthenticatedRequestContext.HasIntelligenceAdministratorRole(User)) return Forbid();
        using var db = await factory.CreateOpenConnectionAsync(ct);
        using var tx = db.BeginTransaction(System.Data.IsolationLevel.Serializable);
        var args = new { tenantId, id, kind, actor };
        var source = await db.QuerySingleOrDefaultAsync<Source>(new CommandDefinition("""
            SELECT e.AccountId,e.RecipientAddress,e.Subject,e.Body,e.Correlation FROM Comms.EligibleEmail e
            WHERE e.TenantId=@tenantId AND e.EntityId=@id AND e.EntityName=@kind
            AND EXISTS(SELECT 1 FROM IAM.[User] WHERE UserId=@actor AND TenantId=@tenantId AND IsDeleted=0 AND IsActive=1)
            AND EXISTS(SELECT 1 FROM Core.NotificationDeliveryProvider WHERE ChannelCode='Email' AND IsActive=1 AND IsDeleted=0
                AND (TenantId=@tenantId OR TenantId IS NULL) AND NULLIF(TRIM(EndpointReference),'') IS NOT NULL AND NULLIF(TRIM(SenderAddress),'') IS NOT NULL)
            AND NOT EXISTS(SELECT 1 FROM Core.Notification WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND ExternalCorrelationId=e.Correlation)
            AND
            """ + " " + NotificationDeliveryService.FutureSchedule, args, tx, cancellationToken: ct));
        if (source is null || !System.Net.Mail.MailAddress.TryCreate(source.RecipientAddress, out var address) || address.Address != source.RecipientAddress)
            return Conflict("Not queued. Verify the active recipient, purpose-specific consent, schedule, email provider and prior requests.");
        var notificationId = await NotificationDeliveryService.QueueInTransactionAsync(db, tx,
            new(tenantId, source.RecipientAddress, null, source.Subject, source.Body, false, kind, kind, id, source.Correlation,
                "Normal", kind == "AppointmentReminder" ? "Appointments" : "Communications", actor, []), ct);
        await db.ExecuteAsync(new CommandDefinition("""
            IF @kind=N'AppointmentReminder'
            BEGIN
                UPDATE Comms.Appointment SET ReminderStatus='Queued',ModifiedByUserId=@actor,ModifiedDateUtc=SYSUTCDATETIME() WHERE TenantId=@tenantId AND AppointmentId=@id;
                INSERT Comms.AppointmentAuditLog (TenantId,AppointmentId,ActionName,Details,CreatedDateUtc,CreatedByUserId,IsDeleted)
                VALUES (@tenantId,@id,'Reminder queued',CONVERT(nvarchar(36),@notificationId),SYSUTCDATETIME(),@actor,0);
            END;
            INSERT Client.AccountActivity(TenantId,AccountId,ActivityType,Title,RelatedEntityType,RelatedEntityId,OccurredAtUtc,CreatedByUserId)
            VALUES(@tenantId,@AccountId,'Communication',CONCAT(@kind,' queued'),@kind,@id,SYSUTCDATETIME(),@actor);
            """, new { tenantId, id, actor, kind, notificationId, source.AccountId }, tx, cancellationToken: ct));
        tx.Commit();
        return Accepted(new { notificationId });
    }

    private sealed record Source(Guid AccountId, string RecipientAddress, string Subject, string Body, string Correlation);
}