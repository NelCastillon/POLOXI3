SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET ARITHABORT ON;
SET NUMERIC_ROUNDABORT OFF;

IF OBJECT_ID(N'AI.ModelSetupCatalog',N'U') IS NULL
BEGIN
 CREATE TABLE AI.ModelSetupCatalog(
  ModelSetupCatalogId uniqueidentifier NOT NULL CONSTRAINT PK_ModelSetupCatalog PRIMARY KEY DEFAULT NEWID(),
  TenantId uniqueidentifier NOT NULL, ModelDeploymentId uniqueidentifier NOT NULL,
  DisplayName nvarchar(200) NOT NULL, Description nvarchar(2000) NULL, IsActive bit NOT NULL DEFAULT 1,
  CreatedDateUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),CreatedByUserId uniqueidentifier NULL,
  ModifiedDateUtc datetime2 NULL,ModifiedByUserId uniqueidentifier NULL,IsDeleted bit NOT NULL DEFAULT 0,
  RowVersion rowversion NOT NULL,
  CONSTRAINT FK_ModelSetupCatalog_Deployment FOREIGN KEY(ModelDeploymentId) REFERENCES AI.ModelDeployment(ModelDeploymentId),
  CONSTRAINT UQ_ModelSetupCatalog_TenantId UNIQUE(TenantId,ModelSetupCatalogId)
 );
 CREATE UNIQUE INDEX UX_ModelSetupCatalog_Deployment ON AI.ModelSetupCatalog(TenantId,ModelDeploymentId) WHERE IsDeleted=0;
END;
IF OBJECT_ID(N'AI.ModuleModelSetup',N'U') IS NULL
BEGIN
 CREATE TABLE AI.ModuleModelSetup(
  ModuleModelSetupId uniqueidentifier NOT NULL CONSTRAINT PK_ModuleModelSetup PRIMARY KEY DEFAULT NEWID(),
  TenantId uniqueidentifier NOT NULL,FeaturePolicyId uniqueidentifier NOT NULL,
  DefaultModelId uniqueidentifier NOT NULL,FallbackModelId uniqueidentifier NULL,
  Temperature decimal(5,2) NOT NULL,MaximumOutputTokens int NOT NULL,TimeoutSeconds int NOT NULL,
  RequiresHumanReview bit NOT NULL,IsEnabled bit NOT NULL,Description nvarchar(2000) NULL,
  CreatedDateUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),CreatedByUserId uniqueidentifier NULL,
  ModifiedDateUtc datetime2 NULL,ModifiedByUserId uniqueidentifier NULL,IsDeleted bit NOT NULL DEFAULT 0,
  RowVersion rowversion NOT NULL,
  CONSTRAINT FK_ModuleModelSetup_Feature FOREIGN KEY(FeaturePolicyId) REFERENCES AI.FeaturePolicy(FeaturePolicyId),
  CONSTRAINT FK_ModuleModelSetup_Default FOREIGN KEY(TenantId,DefaultModelId) REFERENCES AI.ModelSetupCatalog(TenantId,ModelSetupCatalogId),
  CONSTRAINT FK_ModuleModelSetup_Fallback FOREIGN KEY(TenantId,FallbackModelId) REFERENCES AI.ModelSetupCatalog(TenantId,ModelSetupCatalogId),
  CONSTRAINT CK_ModuleModelSetup_Models CHECK(FallbackModelId IS NULL OR FallbackModelId<>DefaultModelId),
  CONSTRAINT CK_ModuleModelSetup_Limits CHECK(Temperature BETWEEN 0 AND 2 AND MaximumOutputTokens BETWEEN 1 AND 1000000 AND TimeoutSeconds BETWEEN 1 AND 600)
 );
 CREATE UNIQUE INDEX UX_ModuleModelSetup_Feature ON AI.ModuleModelSetup(TenantId,FeaturePolicyId) WHERE IsDeleted=0;
END;
INSERT AI.ModelSetupCatalog(TenantId,ModelDeploymentId,DisplayName,IsActive)
SELECT DISTINCT f.TenantId,m.ModelDeploymentId,m.ModelCode,m.IsActive
FROM AI.FeaturePolicy f JOIN AI.ModelDeployment m ON (m.TenantId=f.TenantId OR m.TenantId IS NULL)
JOIN AI.Provider p ON p.ProviderId=m.ProviderId
WHERE f.IsDeleted=0 AND m.IsDeleted=0 AND p.IsDeleted=0 AND p.ProviderTypeCode=N'AZURE_OPENAI' AND m.CapabilityCode=N'CHAT'
AND NOT EXISTS(SELECT 1 FROM AI.ModelSetupCatalog existing WHERE existing.TenantId=f.TenantId AND existing.ModelDeploymentId=m.ModelDeploymentId AND existing.IsDeleted=0);
INSERT AI.ModuleModelSetup(TenantId,FeaturePolicyId,DefaultModelId,FallbackModelId,Temperature,MaximumOutputTokens,TimeoutSeconds,RequiresHumanReview,IsEnabled)
SELECT f.TenantId,f.FeaturePolicyId,primaryModel.ModelSetupCatalogId,fallbackModel.ModelSetupCatalogId,f.Temperature,f.MaximumOutputTokens,f.TimeoutSeconds,f.RequiresHumanReview,f.IsEnabled
FROM AI.FeaturePolicy f JOIN AI.ModelSetupCatalog primaryModel ON primaryModel.TenantId=f.TenantId AND primaryModel.ModelDeploymentId=f.PrimaryModelDeploymentId AND primaryModel.IsDeleted=0
LEFT JOIN AI.ModelSetupCatalog fallbackModel ON fallbackModel.TenantId=f.TenantId AND fallbackModel.ModelDeploymentId=f.FallbackModelDeploymentId AND fallbackModel.IsDeleted=0
WHERE f.IsDeleted=0 AND NOT EXISTS(SELECT 1 FROM AI.ModuleModelSetup existing WHERE existing.TenantId=f.TenantId AND existing.FeaturePolicyId=f.FeaturePolicyId AND existing.IsDeleted=0);
