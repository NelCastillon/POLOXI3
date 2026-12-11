SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
GO
IF OBJECT_ID(N'Core.TenantOnboardingStatus',N'U') IS NULL
CREATE TABLE Core.TenantOnboardingStatus
(
 StatusCode nvarchar(50) NOT NULL PRIMARY KEY,
 StatusName nvarchar(100) NOT NULL,
 TenantId uniqueidentifier NULL REFERENCES Core.Tenant(TenantId),
 CreatedDateUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId uniqueidentifier NULL,
 ModifiedDateUtc datetime2 NULL, ModifiedByUserId uniqueidentifier NULL, IsDeleted bit NOT NULL DEFAULT 0
);
INSERT Core.TenantOnboardingStatus(StatusCode,StatusName)
SELECT source.StatusCode,source.StatusName
FROM (VALUES(N'PendingVerification',N'Awaiting email verification'),(N'PendingApproval',N'Awaiting platform review'),(N'Approved',N'Approved; provisioning required'),(N'Rejected',N'Rejected')) source(StatusCode,StatusName)
WHERE NOT EXISTS(SELECT 1 FROM Core.TenantOnboardingStatus target WHERE target.StatusCode=source.StatusCode);
IF OBJECT_ID(N'Core.TenantOnboardingRequest',N'U') IS NULL
BEGIN
 CREATE TABLE Core.TenantOnboardingRequest
 (
  RequestId uniqueidentifier NOT NULL PRIMARY KEY,
  TenantId uniqueidentifier NOT NULL REFERENCES Core.Tenant(TenantId),
  AgencyName nvarchar(200) NOT NULL, AdministratorName nvarchar(300) NOT NULL, AdministratorEmail nvarchar(254) NOT NULL,
  StatusCode nvarchar(50) NOT NULL REFERENCES Core.TenantOnboardingStatus(StatusCode),
  VerificationHash binary(32) NOT NULL, VerificationExpiresDateUtc datetime2 NOT NULL,
  VerifiedDateUtc datetime2 NULL, ReviewedDateUtc datetime2 NULL, ReviewNotes nvarchar(2000) NULL,
  CreatedDateUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId uniqueidentifier NULL,
	ModifiedDateUtc datetime2 NULL, ModifiedByUserId uniqueidentifier NULL, IsDeleted bit NOT NULL DEFAULT 0,
  CONSTRAINT UQ_TenantOnboardingRequest_TenantRequest UNIQUE(TenantId,RequestId)
 );
 CREATE INDEX IX_TenantOnboardingRequest_Review ON Core.TenantOnboardingRequest(TenantId,StatusCode,CreatedDateUtc) INCLUDE(AgencyName,AdministratorEmail) WHERE IsDeleted=0;
 CREATE UNIQUE INDEX UX_TenantOnboardingRequest_Verification ON Core.TenantOnboardingRequest(VerificationHash);
END;
IF OBJECT_ID(N'Core.TenantOnboardingHistory',N'U') IS NULL
BEGIN
 CREATE TABLE Core.TenantOnboardingHistory
 (
  HistoryId uniqueidentifier NOT NULL PRIMARY KEY,
	TenantId uniqueidentifier NOT NULL REFERENCES Core.Tenant(TenantId), RequestId uniqueidentifier NOT NULL,
  StatusCode nvarchar(50) NOT NULL REFERENCES Core.TenantOnboardingStatus(StatusCode), Notes nvarchar(2000) NULL,
  CreatedDateUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId uniqueidentifier NULL,
	ModifiedDateUtc datetime2 NULL, ModifiedByUserId uniqueidentifier NULL, IsDeleted bit NOT NULL DEFAULT 0,
  CONSTRAINT FK_TenantOnboardingHistory_TenantRequest FOREIGN KEY(TenantId,RequestId) REFERENCES Core.TenantOnboardingRequest(TenantId,RequestId)
 );
 CREATE INDEX IX_TenantOnboardingHistory_Request ON Core.TenantOnboardingHistory(TenantId,RequestId,CreatedDateUtc);
END;
IF NOT EXISTS(SELECT 1 FROM Core.NotificationTemplate WHERE TenantId IS NULL AND TemplateCode=N'TENANT_ONBOARDING_VERIFY' AND IsDeleted=0)
INSERT Core.NotificationTemplate(TemplateId,TenantId,TemplateCode,TemplateName,ChannelCode,SubjectTemplate,BodyTemplate,IsSystemTemplate,IsActive,CreatedDateUtc,IsDeleted)
VALUES(NEWID(),NULL,N'TENANT_ONBOARDING_VERIFY',N'Agency signup email verification',N'Email',N'Verify your AgencyBinder onboarding request',N'Open the verification form: {VerificationUrl}
Enter the verification code included below. The code expires in 30 minutes. Email verification does not grant application access; platform approval and provisioning are required. If you did not request onboarding, ignore this message.',1,1,SYSUTCDATETIME(),0);
IF NOT EXISTS(SELECT 1 FROM Core.ConfigurationSetting WHERE TenantId IS NULL AND SettingKey=N'Onboarding.NotificationTenantId' AND IsDeleted=0)
INSERT Core.ConfigurationSetting(SettingId,TenantId,ScopeCode,SettingKey,SettingValue,DataTypeCode,Description,IsEncrypted,IsReadOnly,ModuleCode,CreatedDateUtc,IsDeleted)
VALUES(NEWID(),NULL,N'Platform',N'Onboarding.NotificationTenantId',NULL,N'String',N'Explicit platform tenant that owns public onboarding notifications and requests. Unset disables public signup.',0,0,N'Onboarding',SYSUTCDATETIME(),0);
IF NOT EXISTS(SELECT 1 FROM Core.ConfigurationSetting WHERE TenantId IS NULL AND SettingKey=N'Onboarding.PublicOrigin' AND IsDeleted=0)
INSERT Core.ConfigurationSetting(SettingId,TenantId,ScopeCode,SettingKey,SettingValue,DataTypeCode,Description,IsEncrypted,IsReadOnly,ModuleCode,CreatedDateUtc,IsDeleted)
VALUES(NEWID(),NULL,N'Platform',N'Onboarding.PublicOrigin',NULL,N'String',N'Trusted public Web HTTPS origin for verification links, without path/query. Unset disables public signup.',0,0,N'Onboarding',SYSUTCDATETIME(),0);
GO
