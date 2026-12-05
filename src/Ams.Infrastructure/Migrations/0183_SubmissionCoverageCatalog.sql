SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF OBJECT_ID(N'Submissions.IntakeCoverageDefinition',N'U') IS NULL
BEGIN
 CREATE TABLE Submissions.IntakeCoverageDefinition
 (
  IntakeCoverageDefinitionId uniqueidentifier NOT NULL DEFAULT NEWID() CONSTRAINT PK_IntakeCoverageDefinition PRIMARY KEY,
  TenantId uniqueidentifier NOT NULL,
  CoverageTypeId uniqueidentifier NULL,
  TemplateId uniqueidentifier NULL,
  LobId uniqueidentifier NULL,
  IsActive bit NOT NULL DEFAULT 1,
  CreatedDateUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId uniqueidentifier NULL,
  ModifiedDateUtc datetime2 NULL, ModifiedByUserId uniqueidentifier NULL, IsDeleted bit NOT NULL DEFAULT 0,
  CONSTRAINT CK_IntakeCoverageDefinition_Source CHECK(CoverageTypeId IS NOT NULL OR TemplateId IS NOT NULL),
  CONSTRAINT FK_IntakeCoverageDefinition_Type FOREIGN KEY(CoverageTypeId) REFERENCES Policy.CoverageType(CoverageTypeId),
  CONSTRAINT FK_IntakeCoverageDefinition_Template FOREIGN KEY(TemplateId) REFERENCES Policy.PolicyCoverageDetailTemplate(TemplateId),
  CONSTRAINT FK_IntakeCoverageDefinition_Lob FOREIGN KEY(LobId) REFERENCES Agency.LineOfBusiness(LobId),
  CONSTRAINT UQ_IntakeCoverageDefinition_Tenant UNIQUE(TenantId,IntakeCoverageDefinitionId)
 );
 CREATE UNIQUE INDEX UX_IntakeCoverageDefinition_Type ON Submissions.IntakeCoverageDefinition(TenantId,CoverageTypeId) WHERE CoverageTypeId IS NOT NULL AND IsDeleted=0;
 CREATE UNIQUE INDEX UX_IntakeCoverageDefinition_Template ON Submissions.IntakeCoverageDefinition(TenantId,TemplateId) WHERE TemplateId IS NOT NULL AND IsDeleted=0;
END;
INSERT Submissions.IntakeCoverageDefinition(TenantId,CoverageTypeId,LobId)
SELECT ct.TenantId,ct.CoverageTypeId,l.LobId
FROM Policy.CoverageType ct
OUTER APPLY(SELECT MIN(CONVERT(char(36),LobId)) LobId FROM Agency.LineOfBusiness
 WHERE TenantId=ct.TenantId AND LobCode=ct.LobCode AND IsActive=1 AND IsDeleted=0 HAVING COUNT(*)=1) l
WHERE ct.IsActive=1 AND ct.IsDeleted=0 AND NOT EXISTS(SELECT 1 FROM Submissions.IntakeCoverageDefinition d WHERE d.TenantId=ct.TenantId AND d.CoverageTypeId=ct.CoverageTypeId AND d.IsDeleted=0);
UPDATE d SET TemplateId=t.TemplateId
FROM Submissions.IntakeCoverageDefinition d JOIN Policy.PolicyCoverageDetailTemplate t ON t.TenantId=d.TenantId AND t.CoverageTypeId=d.CoverageTypeId AND t.IsActive=1 AND t.IsDeleted=0
WHERE d.TemplateId IS NULL AND d.IsDeleted=0 AND (SELECT COUNT(*) FROM Policy.PolicyCoverageDetailTemplate x WHERE x.TenantId=d.TenantId AND x.CoverageTypeId=d.CoverageTypeId AND x.IsActive=1 AND x.IsDeleted=0)=1;
INSERT Submissions.IntakeCoverageDefinition(TenantId,TemplateId,LobId)
SELECT t.TenantId,t.TemplateId,l.LobId
FROM Policy.PolicyCoverageDetailTemplate t
OUTER APPLY(SELECT MIN(CONVERT(char(36),LobId)) LobId FROM Agency.LineOfBusiness
 WHERE TenantId=t.TenantId AND LobCode=t.CoverageCode AND LobName=t.CoverageName AND IsActive=1 AND IsDeleted=0 HAVING COUNT(*)=1) l
WHERE t.IsActive=1 AND t.IsDeleted=0 AND NOT EXISTS(SELECT 1 FROM Submissions.IntakeCoverageDefinition d WHERE d.TenantId=t.TenantId AND d.TemplateId=t.TemplateId AND d.IsDeleted=0);
IF COL_LENGTH(N'Submissions.SubmissionLineCoverageRequirement',N'IntakeCoverageDefinitionId') IS NULL
 ALTER TABLE Submissions.SubmissionLineCoverageRequirement ADD IntakeCoverageDefinitionId uniqueidentifier NULL;
GO
IF NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_SubmissionCoverageRequirement_Definition')
 ALTER TABLE Submissions.SubmissionLineCoverageRequirement ADD CONSTRAINT FK_SubmissionCoverageRequirement_Definition FOREIGN KEY(TenantId,IntakeCoverageDefinitionId) REFERENCES Submissions.IntakeCoverageDefinition(TenantId,IntakeCoverageDefinitionId);
IF EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'Submissions.SubmissionLineCoverageRequirement') AND name=N'UX_SubmissionLineCoverageRequirement_Active')
 DROP INDEX UX_SubmissionLineCoverageRequirement_Active ON Submissions.SubmissionLineCoverageRequirement;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'Submissions.SubmissionLineCoverageRequirement') AND name=N'UX_SubmissionCoverageRequirement_Definition')
 CREATE UNIQUE INDEX UX_SubmissionCoverageRequirement_Definition ON Submissions.SubmissionLineCoverageRequirement(TenantId,SubmissionLineId,IntakeCoverageDefinitionId) WHERE IsDeleted=0;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'Submissions.SubmissionLineCoverageRequirement') AND name=N'UX_SubmissionCoverageRequirement_Tenant')
 CREATE UNIQUE INDEX UX_SubmissionCoverageRequirement_Tenant ON Submissions.SubmissionLineCoverageRequirement(TenantId,CoverageRequirementId);
IF OBJECT_ID(N'Submissions.SubmissionCoverageRequirementField',N'U') IS NULL
BEGIN
 CREATE TABLE Submissions.SubmissionCoverageRequirementField
 (
  CoverageRequirementFieldId uniqueidentifier NOT NULL DEFAULT NEWID() CONSTRAINT PK_SubmissionCoverageRequirementField PRIMARY KEY,
  TenantId uniqueidentifier NOT NULL, CoverageRequirementId uniqueidentifier NOT NULL,
  TemplateFieldId uniqueidentifier NOT NULL,
  FieldCode nvarchar(80) NOT NULL, FieldLabel nvarchar(160) NOT NULL,
  FieldValueTypeCode nvarchar(50) NOT NULL, UnitOfMeasureCode nvarchar(40) NOT NULL,
  ValueText nvarchar(1000) NULL, ValueDecimal decimal(28,8) NULL, ValueBoolean bit NULL, ValueDate date NULL,
  CreatedDateUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId uniqueidentifier NULL,
  ModifiedDateUtc datetime2 NULL, ModifiedByUserId uniqueidentifier NULL, IsDeleted bit NOT NULL DEFAULT 0,
  CONSTRAINT FK_SubmissionCoverageRequirementField_Parent FOREIGN KEY(TenantId,CoverageRequirementId) REFERENCES Submissions.SubmissionLineCoverageRequirement(TenantId,CoverageRequirementId),
  CONSTRAINT FK_SubmissionCoverageRequirementField_Template FOREIGN KEY(TemplateFieldId) REFERENCES Policy.PolicyCoverageDetailTemplateField(TemplateFieldId),
  CONSTRAINT CK_SubmissionCoverageRequirementField_Value CHECK
  ((CASE WHEN ValueText IS NULL THEN 0 ELSE 1 END)+(CASE WHEN ValueDecimal IS NULL THEN 0 ELSE 1 END)+(CASE WHEN ValueBoolean IS NULL THEN 0 ELSE 1 END)+(CASE WHEN ValueDate IS NULL THEN 0 ELSE 1 END)=1)
 );
 CREATE UNIQUE INDEX UX_SubmissionCoverageRequirementField_Active ON Submissions.SubmissionCoverageRequirementField(TenantId,CoverageRequirementId,FieldCode) WHERE IsDeleted=0;
END;
IF EXISTS(SELECT 1 FROM sys.check_constraints WHERE name=N'CK_SubmissionLineCoverageRequirement_Content')
 ALTER TABLE Submissions.SubmissionLineCoverageRequirement DROP CONSTRAINT CK_SubmissionLineCoverageRequirement_Content;
ALTER TABLE Submissions.SubmissionLineCoverageRequirement ADD CONSTRAINT CK_SubmissionLineCoverageRequirement_Content CHECK
(IntakeCoverageDefinitionId IS NOT NULL OR OccurrenceLimit IS NOT NULL OR AggregateLimit IS NOT NULL OR Sublimit IS NOT NULL OR Deductible IS NOT NULL OR Retention IS NOT NULL OR
 NULLIF(LTRIM(RTRIM(CoveredOperations)),N'') IS NOT NULL OR NULLIF(LTRIM(RTRIM(FormsAndEndorsements)),N'') IS NOT NULL OR NULLIF(LTRIM(RTRIM(Exclusions)),N'') IS NOT NULL OR NULLIF(LTRIM(RTRIM(Conditions)),N'') IS NOT NULL);
