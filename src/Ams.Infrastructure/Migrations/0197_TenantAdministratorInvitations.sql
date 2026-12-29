SET XACT_ABORT ON;
IF OBJECT_ID(N'Core.TenantAdministratorInvitation',N'U') IS NULL
BEGIN
	CREATE TABLE Core.TenantAdministratorInvitation(
		InvitationId uniqueidentifier NOT NULL CONSTRAINT PK_TenantAdministratorInvitation PRIMARY KEY,
		TenantId uniqueidentifier NOT NULL REFERENCES Core.Tenant(TenantId),
		RequestId uniqueidentifier NOT NULL REFERENCES Core.TenantOnboardingRequest(RequestId),
		TokenHash char(64) NOT NULL,
		ExpiresDateUtc datetime2 NOT NULL,
		AcceptedDateUtc datetime2 NULL,
		AcceptedUserId uniqueidentifier NULL REFERENCES IAM.[User](UserId),
		RevokedDateUtc datetime2 NULL,
		NotificationId uniqueidentifier NULL,
		CreatedDateUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
		CreatedByUserId uniqueidentifier NULL,
		ModifiedDateUtc datetime2 NULL,
		ModifiedByUserId uniqueidentifier NULL,
		IsDeleted bit NOT NULL DEFAULT 0,
		CONSTRAINT CK_TenantAdministratorInvitation_Expiry CHECK(ExpiresDateUtc>CreatedDateUtc)
	);
	CREATE UNIQUE INDEX UX_TenantAdministratorInvitation_TokenHash ON Core.TenantAdministratorInvitation(TokenHash);
	CREATE UNIQUE INDEX UX_TenantAdministratorInvitation_Current ON Core.TenantAdministratorInvitation(TenantId) WHERE RevokedDateUtc IS NULL AND AcceptedDateUtc IS NULL AND IsDeleted=0;
END;
