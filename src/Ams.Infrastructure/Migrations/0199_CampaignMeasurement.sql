SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO
IF OBJECT_ID(N'Comms.CampaignTracking', N'U') IS NULL
BEGIN
	CREATE TABLE Comms.CampaignTracking (
		CampaignTrackingId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
		TenantId UNIQUEIDENTIFIER NOT NULL,
		CampaignRecipientId UNIQUEIDENTIFIER NOT NULL REFERENCES Comms.CampaignRecipient(CampaignRecipientId),
		Destination NVARCHAR(2048) NULL,
		FirstOpenDateUtc DATETIME2 NULL,
		FirstClickDateUtc DATETIME2 NULL,
		CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
		CreatedByUserId UNIQUEIDENTIFIER NULL,
		ModifiedDateUtc DATETIME2 NULL,
		ModifiedByUserId UNIQUEIDENTIFIER NULL,
		IsDeleted BIT NOT NULL DEFAULT 0
	);
	CREATE UNIQUE INDEX UX_CampaignTracking_Recipient ON Comms.CampaignTracking(TenantId,CampaignRecipientId) WHERE IsDeleted=0;
END;
GO
IF OBJECT_ID(N'Comms.CampaignPolicyAttribution', N'U') IS NULL
BEGIN
	CREATE TABLE Comms.CampaignPolicyAttribution (
		CampaignPolicyAttributionId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
		TenantId UNIQUEIDENTIFIER NOT NULL,
		CampaignRecipientId UNIQUEIDENTIFIER NOT NULL REFERENCES Comms.CampaignRecipient(CampaignRecipientId),
		PolicyId UNIQUEIDENTIFIER NOT NULL REFERENCES Submissions.BoundPolicy(PolicyId),
		Evidence NVARCHAR(500) NOT NULL,
		CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
		CreatedByUserId UNIQUEIDENTIFIER NOT NULL,
		ModifiedDateUtc DATETIME2 NULL,
		ModifiedByUserId UNIQUEIDENTIFIER NULL,
		IsDeleted BIT NOT NULL DEFAULT 0
	);
	CREATE UNIQUE INDEX UX_CampaignPolicyAttribution_Policy ON Comms.CampaignPolicyAttribution(TenantId,PolicyId) WHERE IsDeleted=0;
	CREATE INDEX IX_CampaignPolicyAttribution_Recipient ON Comms.CampaignPolicyAttribution(TenantId,CampaignRecipientId) WHERE IsDeleted=0;
END;
GO
INSERT Client.AccountReferenceOption (AccountReferenceOptionId,TenantId,OptionGroup,OptionCode,OptionName,IsDefault,IsActive,SortOrder,CreatedDateUtc,IsDeleted)
SELECT NEWID(),t.TenantId,N'CommunicationPurpose',N'CAMPAIGN_TRACKING',N'Campaign engagement tracking',0,1,60,SYSUTCDATETIME(),0
FROM Core.Tenant t WHERE t.IsDeleted=0 AND NOT EXISTS (
	SELECT 1 FROM Client.AccountReferenceOption o WHERE o.TenantId=t.TenantId AND o.OptionGroup=N'CommunicationPurpose' AND o.OptionCode=N'CAMPAIGN_TRACKING'
);
