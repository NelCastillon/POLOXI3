:ON ERROR EXIT
SET XACT_ABORT ON;
BEGIN TRANSACTION;
GO
:r src/Ams.Infrastructure/Migrations/0189_EndorsementFinanceRelationships.sql
IF OBJECT_ID(N'Accounting.EndorsementPosting',N'U') IS NULL
	THROW 52900,N'Endorsement posting relationship table is missing.',1;
IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID(N'Accounting.EndorsementPosting'))<>6
	THROW 52901,N'Endorsement posting foreign-key relationships are incomplete.',1;
IF EXISTS(SELECT name FROM (VALUES(N'TenantId'),(N'CreatedDateUtc'),(N'CreatedByUserId'),(N'ModifiedDateUtc'),(N'ModifiedByUserId'),(N'IsDeleted')) required(name)
	WHERE COL_LENGTH(N'Accounting.EndorsementPosting',name) IS NULL)
	THROW 52902,N'Endorsement posting audit fields are incomplete.',1;
GO
ROLLBACK TRANSACTION;
GO
PRINT N'Endorsement finance relationship schema validated; all changes rolled back.';
