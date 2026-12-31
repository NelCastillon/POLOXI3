IF COL_LENGTH('Comms.Appointment','AccountId') IS NULL
	ALTER TABLE Comms.Appointment ADD AccountId uniqueidentifier NULL REFERENCES Client.Account(AccountId);
IF COL_LENGTH('Comms.Appointment','ContactId') IS NULL
	ALTER TABLE Comms.Appointment ADD ContactId uniqueidentifier NULL REFERENCES Client.Contact(ContactId);
IF COL_LENGTH('Comms.MessageThread','ContactId') IS NULL
	ALTER TABLE Comms.MessageThread ADD ContactId uniqueidentifier NULL REFERENCES Client.Contact(ContactId);
GO
CREATE OR ALTER VIEW Comms.EligibleEmail AS
WITH SourceRows AS (
	SELECT a.TenantId,a.AccountId,a.ContactId,a.AppointmentId EntityId,N'AppointmentReminder' EntityName,
		N'APPOINTMENT_REMINDER' Purpose,N'Appointment reminder' Subject,
		CONVERT(nvarchar(max),CONCAT(N'Reminder: ',a.Type,N' on ',CONVERT(char(10),a.ScheduledDate,23),N' at ',CONVERT(char(5),a.ScheduledTime,108),N' (appointment local time).')) Body,
		CONCAT(N'appointment:',a.AppointmentId,N':',CONVERT(char(10),a.ScheduledDate,23),N':',CONVERT(char(5),a.ScheduledTime,108)) Correlation
	FROM Comms.Appointment a WHERE a.IsDeleted=0 AND a.SendReminder=1 AND a.Status IN (N'Scheduled',N'Awaiting Confirmation')
		AND a.ScheduledDate IS NOT NULL AND a.ScheduledTime IS NOT NULL AND a.ScheduledDate>=CONVERT(date,SYSUTCDATETIME())
	UNION ALL
	SELECT t.TenantId,TRY_CONVERT(uniqueidentifier,t.AccountId),t.ContactId,m.MessageId,N'ConversationEmail',N'CLIENT_SERVICE',
		LEFT(t.Subject,200),m.Body,CONCAT(N'conversation:',m.MessageId)
	FROM Comms.MessageThread t JOIN Comms.ThreadMessage m ON m.ThreadId=t.ThreadId
	WHERE t.IsDeleted=0 AND t.OptedOut=0 AND t.Status NOT IN ('Draft','Resolved') AND m.IsDeleted=0
		AND m.Channel='Email' AND m.Direction='Outbound' AND m.IsAutomated=0 AND m.DeliveryStatus='Recorded'
		AND m.DeliveredAtUtc IS NULL AND NULLIF(m.ExternalMessageId,'') IS NULL
)
SELECT s.*,c.Email RecipientAddress FROM SourceRows s
JOIN Client.Account a ON a.AccountId=s.AccountId AND a.TenantId=s.TenantId AND a.IsDeleted=0
JOIN Client.Contact c ON c.ContactId=s.ContactId AND c.TenantId=s.TenantId AND c.IsDeleted=0
JOIN Core.Tenant tenant ON tenant.TenantId=s.TenantId AND tenant.IsActive=1 AND tenant.IsDeleted=0
WHERE NULLIF(TRIM(c.Email),'') IS NOT NULL AND (c.AccountId=a.AccountId OR EXISTS
	(SELECT 1 FROM Client.AccountContact ac WHERE ac.TenantId=a.TenantId AND ac.ContactId=c.ContactId AND ac.AccountId=a.AccountId AND ac.IsActive=1 AND ac.IsDeleted=0))
AND EXISTS (SELECT 1 FROM Client.AccountCommunicationPreference p WHERE p.TenantId=s.TenantId AND p.AccountId=s.AccountId
	AND p.ContactId=s.ContactId AND p.ChannelCode='EMAIL' AND p.CommunicationPurposeCode=s.Purpose AND p.PreferenceStatusCode='OPTED_IN'
	AND p.ConsentDateUtc<=SYSUTCDATETIME() AND p.IsDeleted=0 AND p.PreferredStartTime IS NULL AND p.PreferredEndTime IS NULL)
AND NOT EXISTS (SELECT 1 FROM Client.AccountCommunicationPreference p WHERE p.TenantId=s.TenantId AND p.AccountId=s.AccountId
	AND (p.ContactId=s.ContactId OR p.ContactId IS NULL) AND p.ChannelCode='EMAIL' AND p.PreferenceStatusCode='OPTED_OUT' AND p.IsDeleted=0);