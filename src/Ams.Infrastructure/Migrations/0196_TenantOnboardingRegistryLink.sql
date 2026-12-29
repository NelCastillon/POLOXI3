SET XACT_ABORT ON;
IF COL_LENGTH(N'Core.TenantOnboardingRequest', N'ProvisionedTenantId') IS NULL
	ALTER TABLE Core.TenantOnboardingRequest ADD ProvisionedTenantId uniqueidentifier NULL;
GO
IF NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_TenantOnboardingRequest_ProvisionedTenant')
	ALTER TABLE Core.TenantOnboardingRequest ADD CONSTRAINT FK_TenantOnboardingRequest_ProvisionedTenant FOREIGN KEY(ProvisionedTenantId) REFERENCES Core.Tenant(TenantId);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'Core.TenantOnboardingRequest') AND name=N'UX_TenantOnboardingRequest_ProvisionedTenant')
	CREATE UNIQUE INDEX UX_TenantOnboardingRequest_ProvisionedTenant ON Core.TenantOnboardingRequest(ProvisionedTenantId) WHERE ProvisionedTenantId IS NOT NULL;
