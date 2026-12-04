SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
IF OBJECT_ID(N'DMS.IntakePromotionProgress', N'U') IS NULL
BEGIN
	CREATE TABLE DMS.IntakePromotionProgress
	(
		IntakePromotionProgressId UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_IntakePromotionProgress PRIMARY KEY DEFAULT NEWID(),
		TenantId UNIQUEIDENTIFIER NOT NULL,
		IntakeSessionId UNIQUEIDENTIFIER NOT NULL,
		CorrelationId NVARCHAR(120) NOT NULL,
		CurrentStage INT NOT NULL,
		StatusCode NVARCHAR(30) NOT NULL,
		Message NVARCHAR(4000) NULL,
		TargetEntityId UNIQUEIDENTIFIER NULL,
		CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
		CreatedByUserId UNIQUEIDENTIFIER NULL,
		ModifiedDateUtc DATETIME2 NULL,
		ModifiedByUserId UNIQUEIDENTIFIER NULL,
		IsDeleted BIT NOT NULL DEFAULT 0,
		CONSTRAINT CK_IntakePromotionProgress_Stage CHECK(CurrentStage BETWEEN 1 AND 6),
		CONSTRAINT FK_IntakePromotionProgress_Session FOREIGN KEY(IntakeSessionId) REFERENCES DMS.IntakeSession(IntakeSessionId)
	);
END;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'DMS.IntakePromotionProgress') AND name=N'UX_IntakePromotionProgress_Session')
	CREATE UNIQUE INDEX UX_IntakePromotionProgress_Session ON DMS.IntakePromotionProgress(TenantId, IntakeSessionId) WHERE IsDeleted=0;
IF NOT EXISTS(SELECT 1 FROM Core.ConfigurationSetting WHERE TenantId IS NULL AND ScopeCode=N'Platform' AND SettingKey=N'DocumentIntake.Submission.PromotionStages' AND IsDeleted=0)
	INSERT Core.ConfigurationSetting(SettingId,TenantId,ScopeCode,SettingKey,SettingValue,DataTypeCode,DefaultValue,Description,IsEncrypted,IsReadOnly,ModuleCode,CreatedDateUtc,IsDeleted)
	VALUES(NEWID(),NULL,N'Platform',N'DocumentIntake.Submission.PromotionStages',
	N'["Recheck readiness and required data","Match or create Account","Create Opportunity and coverage line","Create Submission","Link documents and create follow-up work","Complete intake and open Submission"]',N'Json',
	N'["Recheck readiness and required data","Match or create Account","Create Opportunity and coverage line","Create Submission","Link documents and create follow-up work","Complete intake and open Submission"]',
	N'Ordered titles for the six live Submission promotion stages.',0,1,N'DocumentIntake',SYSUTCDATETIME(),0);
