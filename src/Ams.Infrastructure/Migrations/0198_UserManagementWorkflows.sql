SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
IF OBJECT_ID(N'IAM.UserInvitation', N'U') IS NULL
BEGIN
	CREATE TABLE IAM.UserInvitation (
		InvitationId UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_UserInvitation PRIMARY KEY,
		TenantId UNIQUEIDENTIFIER NOT NULL REFERENCES Core.Tenant(TenantId),
		Email NVARCHAR(254) NOT NULL,
		RoleId UNIQUEIDENTIFIER NOT NULL REFERENCES IAM.Role(RoleId),
		TokenHash CHAR(64) NOT NULL,
		ExpiresDateUtc DATETIME2 NOT NULL,
		AcceptedDateUtc DATETIME2 NULL,
		AcceptedUserId UNIQUEIDENTIFIER NULL REFERENCES IAM.[User](UserId),
		RevokedDateUtc DATETIME2 NULL,
		NotificationId UNIQUEIDENTIFIER NULL,
		CreatedDateUtc DATETIME2 NOT NULL CONSTRAINT DF_UserInvitation_Created DEFAULT SYSUTCDATETIME(),
		CreatedByUserId UNIQUEIDENTIFIER NULL,
		ModifiedDateUtc DATETIME2 NULL,
		ModifiedByUserId UNIQUEIDENTIFIER NULL,
		IsDeleted BIT NOT NULL CONSTRAINT DF_UserInvitation_Deleted DEFAULT 0,
		CONSTRAINT CK_UserInvitation_Expiry CHECK (ExpiresDateUtc > CreatedDateUtc)
	);
END;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'IAM.UserInvitation') AND name=N'UX_UserInvitation_Token')
	CREATE UNIQUE INDEX UX_UserInvitation_Token ON IAM.UserInvitation(TokenHash);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'IAM.UserInvitation') AND name=N'UX_UserInvitation_OpenEmail')
	CREATE UNIQUE INDEX UX_UserInvitation_OpenEmail ON IAM.UserInvitation(TenantId,Email) WHERE AcceptedDateUtc IS NULL AND RevokedDateUtc IS NULL AND IsDeleted=0;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'IAM.UserInvitation') AND name=N'IX_UserInvitation_Tenant')
	CREATE INDEX IX_UserInvitation_Tenant ON IAM.UserInvitation(TenantId,CreatedDateUtc);
IF OBJECT_ID(N'IAM.UserTeam', N'U') IS NULL
BEGIN
	CREATE TABLE IAM.UserTeam (
		UserTeamId UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_UserTeam PRIMARY KEY,
		TenantId UNIQUEIDENTIFIER NOT NULL REFERENCES Core.Tenant(TenantId),
		UserId UNIQUEIDENTIFIER NOT NULL REFERENCES IAM.[User](UserId),
		TeamId UNIQUEIDENTIFIER NOT NULL REFERENCES Agency.Team(TeamId),
		CreatedDateUtc DATETIME2 NOT NULL CONSTRAINT DF_UserTeam_Created DEFAULT SYSUTCDATETIME(),
		CreatedByUserId UNIQUEIDENTIFIER NULL,
		ModifiedDateUtc DATETIME2 NULL,
		ModifiedByUserId UNIQUEIDENTIFIER NULL,
		IsDeleted BIT NOT NULL CONSTRAINT DF_UserTeam_Deleted DEFAULT 0
	);
	CREATE UNIQUE INDEX UX_UserTeam_Membership ON IAM.UserTeam(TenantId,UserId,TeamId) WHERE IsDeleted=0;
	CREATE INDEX IX_UserTeam_Team ON IAM.UserTeam(TenantId,TeamId,IsDeleted);
END;
