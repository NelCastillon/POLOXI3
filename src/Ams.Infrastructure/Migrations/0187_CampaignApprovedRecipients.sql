SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO
IF OBJECT_ID(N'Comms.CampaignRecipient',N'U') IS NULL
BEGIN
	CREATE TABLE Comms.CampaignRecipient (
		CampaignRecipientId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
		TenantId UNIQUEIDENTIFIER NOT NULL,
		CampaignId UNIQUEIDENTIFIER NOT NULL REFERENCES Comms.Campaign(CampaignId),
		AccountId UNIQUEIDENTIFIER NOT NULL REFERENCES Client.Account(AccountId),
		ContactId UNIQUEIDENTIFIER NOT NULL REFERENCES Client.Contact(ContactId),
		RetentionCaseId UNIQUEIDENTIFIER NULL REFERENCES Renewal.RetentionCase(RetentionCaseId),
		IsApproved BIT NOT NULL DEFAULT 0,
		ApprovedDateUtc DATETIME2 NULL,
		ApprovedByUserId UNIQUEIDENTIFIER NULL,
		NotificationId UNIQUEIDENTIFIER NULL REFERENCES Core.Notification(NotificationId),
		CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
		CreatedByUserId UNIQUEIDENTIFIER NULL,
		ModifiedDateUtc DATETIME2 NULL,
		ModifiedByUserId UNIQUEIDENTIFIER NULL,
		IsDeleted BIT NOT NULL DEFAULT 0,
		CONSTRAINT CK_CampaignRecipient_Approval CHECK (IsApproved=0 OR (ApprovedDateUtc IS NOT NULL AND ApprovedByUserId IS NOT NULL))
	);
	CREATE UNIQUE INDEX UX_CampaignRecipient_Contact ON Comms.CampaignRecipient(TenantId,CampaignId,ContactId) WHERE IsDeleted=0;
	CREATE UNIQUE INDEX UX_CampaignRecipient_Notification ON Comms.CampaignRecipient(NotificationId) WHERE NotificationId IS NOT NULL;
	CREATE INDEX IX_CampaignRecipient_Campaign ON Comms.CampaignRecipient(TenantId,CampaignId,IsDeleted) INCLUDE(ContactId,AccountId,RetentionCaseId,IsApproved);
END;
GO
CREATE OR ALTER VIEW Comms.CampaignRecipientEligibility AS
SELECT r.*, c.Email, CONCAT(c.FirstName,N' ',c.LastName) ContactName,a.AccountName,
	   CASE WHEN r.RetentionCaseId IS NULL THEN N'MARKETING' ELSE N'RENEWAL' END PurposeCode,
	   CAST(CASE WHEN r.IsApproved=1 AND campaign.IsDeleted=0 AND c.IsDeleted=0 AND a.IsDeleted=0
		   AND NULLIF(LTRIM(RTRIM(c.Email)),N'') IS NOT NULL
		   AND (c.AccountId=r.AccountId OR EXISTS(SELECT 1 FROM Client.AccountContact ac WHERE ac.TenantId=r.TenantId AND ac.AccountId=r.AccountId AND ac.ContactId=r.ContactId AND ac.IsActive=1 AND ac.IsDeleted=0))
		   AND (r.RetentionCaseId IS NULL OR EXISTS(SELECT 1 FROM Renewal.RetentionCase rc WHERE rc.TenantId=r.TenantId AND rc.RetentionCaseId=r.RetentionCaseId AND rc.AccountId=r.AccountId AND rc.IsDeleted=0 AND rc.CompletedDateUtc IS NULL))
		   AND preference.PreferenceStatusCode=N'OPTED_IN' AND preference.ConsentDateUtc IS NOT NULL
		   AND NOT EXISTS(SELECT 1 FROM Client.AccountCommunicationPreference denied WHERE denied.TenantId=r.TenantId AND denied.AccountId=r.AccountId AND (denied.ContactId IS NULL OR denied.ContactId=r.ContactId) AND denied.ChannelCode=N'EMAIL' AND denied.CommunicationPurposeCode=CASE WHEN r.RetentionCaseId IS NULL THEN N'MARKETING' ELSE N'RENEWAL' END AND denied.PreferenceStatusCode=N'OPTED_OUT' AND denied.IsDeleted=0)
		   AND NOT EXISTS(SELECT 1 FROM Comms.OutreachContact denied WHERE denied.TenantId=r.TenantId AND denied.Email=c.Email AND denied.OptedOut=1 AND denied.IsDeleted=0)
		   AND campaign.SuppressOptOut=1
		   THEN 1 ELSE 0 END AS BIT) ConsentEligible,
	   CAST(CASE WHEN preference.PreferredStartTime IS NULL AND preference.PreferredEndTime IS NULL THEN 1
		   WHEN zone.name IS NULL OR preference.PreferredStartTime IS NULL OR preference.PreferredEndTime IS NULL THEN 0
		   WHEN preference.PreferredStartTime=preference.PreferredEndTime THEN 0
		   WHEN preference.PreferredStartTime<preference.PreferredEndTime AND localtime.LocalTime>=preference.PreferredStartTime AND localtime.LocalTime<preference.PreferredEndTime THEN 1
		   WHEN preference.PreferredStartTime>preference.PreferredEndTime AND (localtime.LocalTime>=preference.PreferredStartTime OR localtime.LocalTime<preference.PreferredEndTime) THEN 1
		   ELSE 0 END AS BIT) WithinContactHours,
	   CAST(CASE WHEN campaign.SuppressRecentContacts=0 THEN 0 ELSE CASE WHEN EXISTS(
		   SELECT 1 FROM Core.Notification recent WHERE recent.TenantId=r.TenantId AND recent.RecipientAddress=c.Email AND recent.IsDeleted=0 AND recent.StatusCode=N'Sent' AND recent.NotificationId<>COALESCE(r.NotificationId,'00000000-0000-0000-0000-000000000000') AND recent.SentDateUtc>=DATEADD(day,-CASE WHEN campaign.FollowUpDays>0 THEN campaign.FollowUpDays ELSE 1 END,SYSUTCDATETIME())
	   ) THEN 1 ELSE 0 END END AS BIT) RecentlyContacted
FROM Comms.CampaignRecipient r
JOIN Comms.Campaign campaign ON campaign.TenantId=r.TenantId AND campaign.CampaignId=r.CampaignId
JOIN Client.Contact c ON c.TenantId=r.TenantId AND c.ContactId=r.ContactId
JOIN Client.Account a ON a.TenantId=r.TenantId AND a.AccountId=r.AccountId
OUTER APPLY(SELECT TOP(1) p.* FROM Client.AccountCommunicationPreference p WHERE p.TenantId=r.TenantId AND p.AccountId=r.AccountId AND (p.ContactId=r.ContactId OR p.ContactId IS NULL) AND p.ChannelCode=N'EMAIL' AND p.CommunicationPurposeCode=CASE WHEN r.RetentionCaseId IS NULL THEN N'MARKETING' ELSE N'RENEWAL' END AND p.IsDeleted=0 ORDER BY CASE WHEN p.ContactId=r.ContactId THEN 0 ELSE 1 END,p.ModifiedDateUtc DESC,p.CreatedDateUtc DESC) preference
LEFT JOIN sys.time_zone_info zone ON zone.name=preference.PreferredTimeZoneCode
CROSS APPLY(SELECT CONVERT(time,SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE COALESCE(zone.name,N'UTC')) LocalTime) localtime
WHERE r.IsDeleted=0;
