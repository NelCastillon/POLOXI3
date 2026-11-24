SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;
IF EXISTS(SELECT 1 FROM POLOXI.Legal_RPValue v JOIN POLOXI.Legal_RPRecord r ON r.TenantId=v.TenantId AND r.RecordId=v.RecordId JOIN POLOXI.Legal_RPField f ON f.FieldCode=v.FieldCode WHERE f.SectionCode<>r.SectionCode OR (f.TenantId IS NOT NULL AND f.TenantId<>v.TenantId))
 THROW 51005,'Existing RP field scope mismatch requires explicit data review before migration.',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'POLOXI.Legal_DecisionMatter') AND name=N'UX_RPMatter_TenantKey')
 CREATE UNIQUE INDEX UX_RPMatter_TenantKey ON POLOXI.Legal_DecisionMatter(TenantId,DecisionMatterId);
IF NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_RPProfile_TenantMatter')
 ALTER TABLE POLOXI.Legal_RPProfile WITH CHECK ADD CONSTRAINT FK_RPProfile_TenantMatter FOREIGN KEY(TenantId,MatterId) REFERENCES POLOXI.Legal_DecisionMatter(TenantId,DecisionMatterId);
IF COL_LENGTH(N'POLOXI.Legal_RPRecord',N'SourceVersionId') IS NULL ALTER TABLE POLOXI.Legal_RPRecord ADD SourceVersionId UNIQUEIDENTIFIER NULL REFERENCES POLOXI.Legal_MatterDocumentVersion(LegalDocumentVersionId);
IF COL_LENGTH(N'POLOXI.Legal_RPRecord',N'SourcePassageId') IS NULL ALTER TABLE POLOXI.Legal_RPRecord ADD SourcePassageId UNIQUEIDENTIFIER NULL REFERENCES POLOXI.Legal_DocumentPassage(LegalDocumentPassageId);
IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name=N'CK_RPRecord_PassageVersion')
  EXEC(N'ALTER TABLE POLOXI.Legal_RPRecord WITH CHECK ADD CONSTRAINT CK_RPRecord_PassageVersion CHECK(SourcePassageId IS NULL OR SourceVersionId IS NOT NULL);');
COMMIT TRANSACTION;
GO
CREATE OR ALTER TRIGGER POLOXI.TR_RPRecord_SourceScope ON POLOXI.Legal_RPRecord AFTER INSERT,UPDATE AS
BEGIN
 SET NOCOUNT ON;
  IF EXISTS(SELECT 1 FROM inserted i JOIN POLOXI.Legal_RPValue v ON v.TenantId=i.TenantId AND v.RecordId=i.RecordId JOIN POLOXI.Legal_RPField f ON f.FieldCode=v.FieldCode WHERE f.SectionCode<>i.SectionCode OR (f.TenantId IS NOT NULL AND f.TenantId<>i.TenantId))
 THROW 51005,'RP section changes must preserve field and tenant scope.',1;
 IF EXISTS(SELECT 1 FROM inserted i JOIN POLOXI.Legal_RPProfile p ON p.TenantId=i.TenantId AND p.ProfileId=i.ProfileId
 WHERE i.SourceVersionId IS NOT NULL AND NOT EXISTS(
 SELECT 1 FROM POLOXI.Legal_MatterDocumentVersion v JOIN POLOXI.Legal_MatterDocument d ON d.LegalDocumentId=v.LegalDocumentId AND d.TenantId=v.TenantId
 WHERE v.LegalDocumentVersionId=i.SourceVersionId AND v.TenantId=i.TenantId AND d.DecisionMatterId=p.MatterId
 AND (i.SourcePassageId IS NULL OR EXISTS(SELECT 1 FROM POLOXI.Legal_DocumentPassage x WHERE x.LegalDocumentPassageId=i.SourcePassageId AND x.LegalDocumentVersionId=v.LegalDocumentVersionId AND x.TenantId=i.TenantId))))
 THROW 51004,'RP source must belong to the same tenant, matter and document version.',1;
END;
GO
CREATE OR ALTER TRIGGER POLOXI.TR_RPValue_SectionScope ON POLOXI.Legal_RPValue AFTER INSERT,UPDATE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted i JOIN POLOXI.Legal_RPRecord r ON r.TenantId=i.TenantId AND r.RecordId=i.RecordId
 JOIN POLOXI.Legal_RPField f ON f.FieldCode=i.FieldCode WHERE f.SectionCode<>r.SectionCode OR (f.TenantId IS NOT NULL AND f.TenantId<>i.TenantId))
 THROW 51005,'RP field must belong to the record section and tenant.',1;
END;
GO
