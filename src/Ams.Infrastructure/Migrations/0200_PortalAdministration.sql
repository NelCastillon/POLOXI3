IF SCHEMA_ID(N'Portal') IS NULL EXEC(N'CREATE SCHEMA Portal');

IF OBJECT_ID(N'Portal.PortalConfigItem', N'U') IS NULL
BEGIN
	CREATE TABLE Portal.PortalConfigItem (
		PortalConfigItemId UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_PortalConfigItem PRIMARY KEY,
		TenantId UNIQUEIDENTIFIER NOT NULL REFERENCES Core.Tenant(TenantId),
		Kind NVARCHAR(100) NOT NULL,
		Code NVARCHAR(200) NOT NULL,
		Name NVARCHAR(250) NOT NULL,
		Category NVARCHAR(100) NULL,
		Description NVARCHAR(2000) NULL,
		ConfigurationJson NVARCHAR(MAX) NULL,
		IsActive BIT NOT NULL,
		SortOrder INT NOT NULL,
		CreatedDateUtc DATETIME2 NOT NULL,
		CreatedByUserId UNIQUEIDENTIFIER NULL,
		ModifiedDateUtc DATETIME2 NULL,
		ModifiedByUserId UNIQUEIDENTIFIER NULL,
		IsDeleted BIT NOT NULL
	);
	CREATE INDEX IX_PortalConfigItem_Tenant_Kind ON Portal.PortalConfigItem(TenantId, Kind, IsDeleted);
END;

IF OBJECT_ID(N'Client.PortalInvite', N'U') IS NULL
BEGIN
	CREATE TABLE Client.PortalInvite (
		PortalInviteId UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_PortalInvite PRIMARY KEY,
		TenantId UNIQUEIDENTIFIER NOT NULL REFERENCES Core.Tenant(TenantId),
		ContactId UNIQUEIDENTIFIER NOT NULL REFERENCES Client.Contact(ContactId),
		AccountId UNIQUEIDENTIFIER NOT NULL REFERENCES Client.Account(AccountId),
		InviteToken NVARCHAR(128) NOT NULL,
		InviteEmail NVARCHAR(300) NOT NULL,
		StatusCode NVARCHAR(50) NOT NULL,
		SentDateUtc DATETIME2 NULL,
		ExpiresDateUtc DATETIME2 NOT NULL,
		AcceptedDateUtc DATETIME2 NULL,
		CreatedDateUtc DATETIME2 NOT NULL,
		CreatedByUserId UNIQUEIDENTIFIER NULL,
		ModifiedDateUtc DATETIME2 NULL,
		ModifiedByUserId UNIQUEIDENTIFIER NULL,
		IsDeleted BIT NOT NULL
	);
	CREATE INDEX IX_PortalInvite_Tenant_Created ON Client.PortalInvite(TenantId, IsDeleted, CreatedDateUtc DESC);
END;
