SET NOCOUNT ON;
IF CONVERT(int,SERVERPROPERTY('ProductMajorVersion'))<>16 OR NOT EXISTS(SELECT 1 FROM sys.databases WHERE name=DB_NAME() AND compatibility_level=160)
 THROW 53210,'SQL Server 2022 and compatibility 160 required.',1;
IF (SELECT COUNT(*) FROM sys.tables)<>983 OR (SELECT COUNT(*) FROM sys.foreign_keys)<>843
 OR (SELECT COUNT(*) FROM sys.indexes i JOIN sys.tables t ON t.object_id=i.object_id WHERE i.index_id>0)<>2166
 OR OBJECT_ID('Finance.JournalControl','V') IS NULL OR OBJECT_ID('Finance.PostJournalToLedger','P') IS NULL
 OR OBJECT_ID('Finance.CaptureTrialBalance','P') IS NULL OR OBJECT_ID('Accounting.PostEndorsement','P') IS NULL
 OR (SELECT COUNT(*) FROM sys.triggers WHERE name IN ('TR_LedgerProjection_GL','TR_PeriodOwner_GL','TR_BankReconciliation_GL'))<>3
 THROW 53211,'Schema inventory differs from reviewed release.',1;
IF EXISTS(SELECT 1 FROM sys.foreign_keys WHERE is_disabled=1 OR is_not_trusted=1)
 OR EXISTS(SELECT 1 FROM sys.check_constraints WHERE is_disabled=1 OR is_not_trusted=1)
 OR EXISTS(SELECT 1 FROM sys.indexes WHERE is_disabled=1) OR EXISTS(SELECT 1 FROM sys.triggers WHERE is_disabled=1)
 OR EXISTS(SELECT 1 FROM sys.synonyms) OR EXISTS(SELECT 1 FROM sys.external_data_sources)
 OR EXISTS(SELECT 1 FROM sys.sql_expression_dependencies WHERE referenced_database_name IS NOT NULL OR referenced_server_name IS NOT NULL)
 THROW 53212,'Disabled, untrusted or external dependency detected.',1;
