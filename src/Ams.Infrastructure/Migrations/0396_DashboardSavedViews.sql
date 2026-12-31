IF SCHEMA_ID(N'Analytics') IS NULL EXEC(N'CREATE SCHEMA Analytics');

IF OBJECT_ID(N'Analytics.DashboardSavedView', N'U') IS NULL
BEGIN
	CREATE TABLE Analytics.DashboardSavedView
	(
		TenantId UNIQUEIDENTIFIER NOT NULL,
		UserId UNIQUEIDENTIFIER NOT NULL,
		DashboardCode NVARCHAR(32) NOT NULL,
		ViewName NVARCHAR(80) NOT NULL,
		FilterCode NVARCHAR(32) NOT NULL,
		SortCode NVARCHAR(32) NOT NULL,
		LayoutCode NVARCHAR(32) NOT NULL,
		SearchTerm NVARCHAR(160) NOT NULL,
		CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
		CreatedByUserId UNIQUEIDENTIFIER NOT NULL,
		ModifiedDateUtc DATETIME2 NULL,
		ModifiedByUserId UNIQUEIDENTIFIER NULL,
		IsDeleted BIT NOT NULL DEFAULT 0,
		CONSTRAINT PK_DashboardSavedView PRIMARY KEY (TenantId, UserId, DashboardCode, ViewName),
		CONSTRAINT FK_DashboardSavedView_Tenant FOREIGN KEY (TenantId) REFERENCES Core.Tenant(TenantId),
		CONSTRAINT FK_DashboardSavedView_User FOREIGN KEY (UserId) REFERENCES IAM.[User](UserId),
		CONSTRAINT CK_DashboardSavedView_Dashboard CHECK (DashboardCode IN (N'executive', N'branch-performance'))
	);
END;
