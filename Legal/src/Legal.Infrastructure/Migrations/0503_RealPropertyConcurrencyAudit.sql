SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'POLOXI.Legal_RPProfile',N'U') IS NULL THROW 51000,'RP profile schema is required.',1;
IF COL_LENGTH(N'POLOXI.Legal_RPProfile',N'RowVersion') IS NULL ALTER TABLE POLOXI.Legal_RPProfile ADD RowVersion ROWVERSION NOT NULL;
IF COL_LENGTH(N'POLOXI.Legal_RPRecord',N'RowVersion') IS NULL ALTER TABLE POLOXI.Legal_RPRecord ADD RowVersion ROWVERSION NOT NULL;
IF OBJECT_ID(N'POLOXI.Legal_RPChange',N'U') IS NULL
BEGIN
 CREATE TABLE POLOXI.Legal_RPChange(
 ChangeId UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID() PRIMARY KEY,
 ProfileId UNIQUEIDENTIFIER NOT NULL,
 RecordId UNIQUEIDENTIFIER NULL,
 ChangeKind NVARCHAR(40) NOT NULL,
 BeforeJson NVARCHAR(MAX) NULL CHECK(BeforeJson IS NULL OR ISJSON(BeforeJson)=1),
 AfterJson NVARCHAR(MAX) NULL CHECK(AfterJson IS NULL OR ISJSON(AfterJson)=1),
 TenantId UNIQUEIDENTIFIER NOT NULL,
 CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
 CreatedByUserId UNIQUEIDENTIFIER NULL,
 ModifiedDateUtc DATETIME2 NULL,
 ModifiedByUserId UNIQUEIDENTIFIER NULL,
 IsDeleted BIT NOT NULL DEFAULT 0,
 CONSTRAINT FK_RPChange_Profile FOREIGN KEY(TenantId,ProfileId) REFERENCES POLOXI.Legal_RPProfile(TenantId,ProfileId),
 CONSTRAINT FK_RPChange_Record FOREIGN KEY(TenantId,RecordId) REFERENCES POLOXI.Legal_RPRecord(TenantId,RecordId));
 CREATE INDEX IX_RPChange_Profile ON POLOXI.Legal_RPChange(TenantId,ProfileId,CreatedDateUtc);
END;
COMMIT TRANSACTION;
GO
CREATE OR ALTER TRIGGER POLOXI.TR_RPChange_Immutable ON POLOXI.Legal_RPChange
AFTER UPDATE,DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM deleted) THROW 51003,'Real Property change history is immutable.',1;
END;
GO
-- Baseline captures only current saved state; it does not invent past revisions.
INSERT POLOXI.Legal_RPChange(ProfileId,ChangeKind,AfterJson,TenantId)
SELECT p.ProfileId,N'BASELINE',
 (SELECT p.Summary,p.DecisionContractCode,
 JSON_QUERY((SELECT r.RecordId,r.SectionCode,r.Title,r.SourceReference,r.IsDeleted,
 JSON_QUERY((SELECT v.FieldCode,v.TextValue,v.DateValue,v.NumberValue,v.IsDeleted FROM POLOXI.Legal_RPValue v WHERE v.TenantId=r.TenantId AND v.RecordId=r.RecordId FOR JSON PATH)) AS [Values]
 FROM POLOXI.Legal_RPRecord r WHERE r.TenantId=p.TenantId AND r.ProfileId=p.ProfileId FOR JSON PATH)) AS Records
 FOR JSON PATH,WITHOUT_ARRAY_WRAPPER),p.TenantId
FROM POLOXI.Legal_RPProfile p WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_RPChange c WHERE c.TenantId=p.TenantId AND c.ProfileId=p.ProfileId AND c.ChangeKind=N'BASELINE');
