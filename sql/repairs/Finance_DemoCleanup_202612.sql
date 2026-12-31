-- One-time, database-specific repair. Defaults to rollback. Never register as a migration.
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_WARNINGS ON;
SET ANSI_PADDING ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 10000;
IF DB_NAME()<>N'AmsPoloxi' OR @@TRANCOUNT<>0 THROW 52830,'Wrong database or ambient transaction.',1;
DECLARE @tenant uniqueidentifier='00000000-0000-0000-0000-000000000001', @now datetime2=SYSUTCDATETIME(), @batch uniqueidentifier=NEWID(), @new uniqueidentifier=NEWID();
DECLARE @ids TABLE(id uniqueidentifier PRIMARY KEY, code nvarchar(30), reason nvarchar(200));
INSERT @ids VALUES
('CCDF4262-82F9-4C72-8A30-728430393A61','JE-2024-0001','Authorized retirement of unlinked demo header from 02_Finance_SeedData.sql'),
('572B0712-9280-48D3-93A4-C81D30F9C68F','JE-2024-0002','Authorized retirement of unlinked demo header from 02_Finance_SeedData.sql'),
('9FD83CE4-C8EB-49D2-9FAA-9327E44FEB7B','2024-Q1','Retire overlapping seed summary; retain monthly periods'),
('D13D6D57-39BB-418F-83F2-F79CDE83B2D7','2024-FY','Retire overlapping seed summary; retain monthly periods'),
('12FCC6DF-505C-4D41-8CBD-BCCC8C542454','2026-05','Retire unreferenced duplicate; keep referenced May period');
BEGIN TRY
 BEGIN TRANSACTION;
 IF @now<'20261201' OR @now>='20270101' THROW 52831,'Outside authorized UTC month.',1;
 IF NOT EXISTS(SELECT 1 FROM sys.triggers WHERE object_id=OBJECT_ID('Finance.TR_JournalStatus_GL') AND is_disabled=0) THROW 52832,'Expected journal guard missing.',1;
 SELECT j.* INTO #journals FROM Finance.JournalEntry j WITH(TABLOCKX,HOLDLOCK) JOIN @ids x ON x.id=j.JournalEntryId AND x.code=j.EntryNumber
 WHERE j.TenantId=@tenant AND j.IsDeleted=0 AND j.StatusCode='Posted' AND j.TotalDebit=j.TotalCredit AND j.CreatedByUserId IS NULL AND j.ModifiedDateUtc IS NULL
 AND j.SourceEventId IS NULL AND j.EntryTypeCode IS NULL AND j.PolicyId IS NULL AND j.PolicyTermId IS NULL AND CONVERT(date,j.CreatedDateUtc)='20260426'
 AND ((x.code='JE-2024-0001' AND j.Description='January service revenue recognized' AND j.TotalDebit=15000 AND j.EntryDate='20260327')
 OR (x.code='JE-2024-0002' AND j.Description='Accrual of January payroll expenses' AND j.TotalDebit=28500 AND j.EntryDate='20260411'));
 IF @@ROWCOUNT<>2 THROW 52833,'Demo journal fingerprint changed or already repaired.',1;
 IF EXISTS(SELECT 1 FROM #journals j WHERE EXISTS(SELECT 1 FROM Finance.JournalEntryLine WITH(HOLDLOCK) WHERE JournalEntryId=j.JournalEntryId)
 OR EXISTS(SELECT 1 FROM Finance.JournalEntry WHERE SourceEventId=j.JournalEntryId)
 OR EXISTS(SELECT 1 FROM Commission.CommissionAccrualEntry WITH(HOLDLOCK) WHERE JournalEntryId=j.JournalEntryId)
 OR EXISTS(SELECT 1 FROM Finance.DeferredRevenueRecognition WITH(HOLDLOCK) WHERE JournalEntryId=j.JournalEntryId)
 OR EXISTS(SELECT 1 FROM Accounting.PolicyAccountingState WITH(HOLDLOCK) WHERE JournalEntryId=j.JournalEntryId)
 OR EXISTS(SELECT 1 FROM Billing.EndorsementCredit WITH(HOLDLOCK) WHERE JournalEntryId=j.JournalEntryId)
 OR EXISTS(SELECT 1 FROM Billing.EndorsementCreditAllocation WITH(HOLDLOCK) WHERE j.JournalEntryId IN (JournalEntryId,ReversalJournalEntryId))
 OR EXISTS(SELECT 1 FROM Accounting.EndorsementPosting WITH(HOLDLOCK) WHERE JournalEntryId=j.JournalEntryId)) THROW 52834,'Journal dependency found.',1;
 SELECT p.* INTO #periods FROM Finance.AccountingPeriod p WITH(TABLOCKX,HOLDLOCK) JOIN @ids x ON x.id=p.AccountingPeriodId AND x.code=p.PeriodCode
 WHERE p.TenantId=@tenant AND p.StatusCode='Open' AND p.IsDeleted=0 AND p.ModifiedDateUtc IS NULL AND
 ((p.StartDate='20240101' AND ((p.PeriodCode='2024-Q1' AND p.EndDate='20240331') OR (p.PeriodCode='2024-FY' AND p.EndDate='20241231')))
 OR (p.PeriodCode='2026-05' AND p.StartDate='20260501' AND p.EndDate='20260531' AND EXISTS(SELECT 1 FROM Finance.AccountingPeriod k WHERE k.AccountingPeriodId='151FA1DF-AFC2-43DF-B0C2-2785F220F891' AND k.TenantId=@tenant AND k.IsDeleted=0 AND k.StartDate=p.StartDate AND k.EndDate=p.EndDate AND k.StatusCode=p.StatusCode)));
 IF @@ROWCOUNT<>3 THROW 52835,'Period fingerprint changed.',1;
 IF EXISTS(SELECT 1 FROM #periods p WHERE EXISTS(SELECT 1 FROM Finance.PeriodCloseEntry WITH(HOLDLOCK) WHERE AccountingPeriodId=p.AccountingPeriodId)
 OR EXISTS(SELECT 1 FROM Finance.TrialBalanceSnapshot WITH(HOLDLOCK) WHERE AccountingPeriodId=p.AccountingPeriodId)
 OR EXISTS(SELECT 1 FROM Finance.GeneralLedgerEntry WITH(HOLDLOCK) WHERE AccountingPeriodId=p.AccountingPeriodId)) THROW 52836,'Period dependency found.',1;
 UPDATE p SET IsDeleted=1,ModifiedDateUtc=@now FROM Finance.AccountingPeriod p JOIN #periods b ON p.AccountingPeriodId=b.AccountingPeriodId WHERE p.TenantId=@tenant;
 INSERT Finance.AccountingPeriod(AccountingPeriodId,TenantId,PeriodCode,PeriodName,StartDate,EndDate,StatusCode,CreatedDateUtc,IsDeleted)
 VALUES(@new,@tenant,'2026-12','December 2026','20261201','20261231','Open',@now,0);
 -- Exclusive table and schema locks remain held until commit or rollback. No other session can write during this exception.
 DISABLE TRIGGER Finance.TR_JournalStatus_GL ON Finance.JournalEntry;
 UPDATE j SET IsDeleted=1,ModifiedDateUtc=@now FROM Finance.JournalEntry j JOIN #journals b ON j.JournalEntryId=b.JournalEntryId WHERE j.TenantId=@tenant;
 IF @@ROWCOUNT<>2 THROW 52837,'Unexpected journal count.',1;
 ENABLE TRIGGER Finance.TR_JournalStatus_GL ON Finance.JournalEntry;
 INSERT @ids VALUES(@new,'2026-12','Open authorized current monthly posting period');
 INSERT Audit.AuditLog(AuditLogId,TenantId,EntityName,EntityId,EventTypeCode,ActionName,PerformedDateUtc,CorrelationId,SourceName,ChangeComment,IsSystemGenerated,CreatedDateUtc,OldValues,NewValues,IsDeleted)
 SELECT NEWID(),@tenant,CASE WHEN j.JournalEntryId IS NULL THEN 'Finance.AccountingPeriod' ELSE 'Finance.JournalEntry' END,x.id,
 CASE WHEN x.id=@new THEN 'Create' ELSE 'Update' END,'Finance calendar and demo cleanup',@now,@batch,'SQL maintenance',CONCAT(x.reason,'; SQL login: ',ORIGINAL_LOGIN()),1,@now,
 COALESCE((SELECT b.* FROM #journals b WHERE b.JournalEntryId=x.id FOR JSON PATH,WITHOUT_ARRAY_WRAPPER),(SELECT b.* FROM #periods b WHERE b.AccountingPeriodId=x.id FOR JSON PATH,WITHOUT_ARRAY_WRAPPER)),
 COALESCE((SELECT a.* FROM Finance.JournalEntry a WHERE a.JournalEntryId=x.id FOR JSON PATH,WITHOUT_ARRAY_WRAPPER),(SELECT a.* FROM Finance.AccountingPeriod a WHERE a.AccountingPeriodId=x.id FOR JSON PATH,WITHOUT_ARRAY_WRAPPER)),0
 FROM @ids x LEFT JOIN #journals j ON j.JournalEntryId=x.id;
 IF (SELECT COUNT(*) FROM Audit.AuditLog WHERE CorrelationId=@batch AND ISJSON(NewValues)=1 AND (EntityId=@new OR (ISJSON(OldValues)=1 AND JSON_VALUE(NewValues,'$.IsDeleted')='true')))<>6 THROW 52838,'Audit incomplete.',1;
 IF EXISTS(SELECT 1 FROM Finance.AccountingPeriod a JOIN Finance.AccountingPeriod b ON a.TenantId=b.TenantId AND a.AccountingPeriodId<b.AccountingPeriodId AND a.StartDate<=b.EndDate AND b.StartDate<=a.EndDate WHERE a.TenantId=@tenant AND a.IsDeleted=0 AND b.IsDeleted=0)
 OR EXISTS(SELECT 1 FROM Finance.JournalControl WHERE TenantId=@tenant AND ControlStatus='Missing journal lines')
 OR (SELECT COUNT(*) FROM Finance.AccountingPeriod WHERE TenantId=@tenant AND IsDeleted=0 AND StatusCode='Open' AND CONVERT(date,@now) BETWEEN StartDate AND EndDate)<>1
 OR NOT EXISTS(SELECT 1 FROM sys.triggers WHERE object_id=OBJECT_ID('Finance.TR_JournalStatus_GL') AND is_disabled=0) THROW 52839,'Postconditions failed.',1;
 IF TRY_CONVERT(int,SESSION_CONTEXT(N'CommitDemoCleanup202612'))=1 BEGIN COMMIT; SELECT 'Committed' Result,@batch AuditCorrelationId; END
 ELSE BEGIN ROLLBACK; SELECT 'Rehearsal rolled back' Result; END;
END TRY
BEGIN CATCH
 IF @@TRANCOUNT>0 ROLLBACK;
 THROW;
END CATCH;
