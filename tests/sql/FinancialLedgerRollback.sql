SET NOCOUNT ON;
SET XACT_ABORT ON;
IF @@TRANCOUNT = 0 THROW 52800, 'Run inside an outer rollback-only transaction.', 1;
DECLARE @tenant uniqueidentifier, @a uniqueidentifier, @b uniqueidentifier, @journal uniqueidentifier=NEWID(), @reverse uniqueidentifier=NEWID(), @period uniqueidentifier=NEWID(), @day date='20991230';
SELECT TOP(1) @tenant=a.TenantId,@a=a.ChartOfAccountId,@b=b.ChartOfAccountId
FROM Finance.ChartOfAccount a JOIN Finance.ChartOfAccount b ON b.TenantId=a.TenantId AND a.ChartOfAccountId<>b.ChartOfAccountId
WHERE a.IsActive=1 AND a.IsPostable=1 AND a.IsDeleted=0 AND b.IsActive=1 AND b.IsPostable=1 AND b.IsDeleted=0
AND (a.CompanyId=b.CompanyId OR (a.CompanyId IS NULL AND b.CompanyId IS NULL))
AND (a.CurrencyCode=b.CurrencyCode OR (a.CurrencyCode IS NULL AND b.CurrencyCode IS NULL))
AND NOT EXISTS(SELECT 1 FROM Finance.AccountingPeriod p WHERE p.TenantId=a.TenantId AND p.IsDeleted=0 AND @day BETWEEN p.StartDate AND p.EndDate);
IF @tenant IS NULL THROW 52801, 'Two compatible chart accounts are required.', 1;
INSERT Finance.AccountingPeriod(AccountingPeriodId,TenantId,PeriodCode,PeriodName,StartDate,EndDate,StatusCode,IsDeleted,CreatedDateUtc)
VALUES(@period,@tenant,N'GL-TEST',N'Rollback validation',@day,@day,N'Open',0,SYSUTCDATETIME());
INSERT Finance.JournalEntry(JournalEntryId,TenantId,EntryNumber,EntryDate,TotalDebit,TotalCredit,StatusCode,IsDeleted,CreatedDateUtc)
VALUES(@journal,@tenant,CONVERT(nvarchar(36),@journal),@day,10.25,10.25,N'Draft',0,SYSUTCDATETIME());
INSERT Finance.JournalEntryLine(JournalEntryLineId,JournalEntryId,[LineNo],ChartOfAccountId,DebitAmount,CreditAmount,TenantId)
VALUES(NEWID(),@journal,1,@a,10.25,0,@tenant),(NEWID(),@journal,2,@b,0,10.25,@tenant);
IF EXISTS(SELECT 1 FROM Finance.GeneralLedgerEntry WHERE AccountingPeriodId=@period) THROW 52802, 'Draft posted.', 1;
UPDATE Finance.JournalEntry SET StatusCode=N'Posted' WHERE JournalEntryId=@journal AND TenantId=@tenant;
EXEC Finance.PostJournalToLedger @tenant,@journal;
IF (SELECT COUNT(*) FROM Finance.GeneralLedgerEntry WHERE AccountingPeriodId=@period AND TenantId=@tenant)<>2 THROW 52803,'Posting or replay failed.',1;
INSERT Finance.JournalEntry(JournalEntryId,TenantId,EntryNumber,EntryDate,TotalDebit,TotalCredit,StatusCode,IsDeleted,CreatedDateUtc,SourceEventId,EntryTypeCode)
VALUES(@reverse,@tenant,CONVERT(nvarchar(36),@reverse),@day,10.25,10.25,N'Posted',0,SYSUTCDATETIME(),@journal,N'ManualReversal');
INSERT Finance.JournalEntryLine(JournalEntryLineId,JournalEntryId,[LineNo],ChartOfAccountId,DebitAmount,CreditAmount,TenantId)
SELECT NEWID(),@reverse,[LineNo],ChartOfAccountId,CreditAmount,DebitAmount,TenantId FROM Finance.JournalEntryLine WHERE JournalEntryId=@journal AND TenantId=@tenant;
IF (SELECT COUNT(*) FROM Finance.JournalControl WHERE TenantId=@tenant AND JournalEntryId IN (@journal,@reverse) AND ControlStatus=N'GL verified')<>2 THROW 52804,'Reversal failed.',1;
IF EXISTS(SELECT 1 FROM Finance.GeneralLedgerEntry WHERE AccountingPeriodId=@period GROUP BY ChartOfAccountId HAVING SUM(DebitAmount)<>SUM(CreditAmount)) THROW 52805,'Reversal did not offset each account.',1;
SELECT COUNT(*) AS VerifiedLines FROM Finance.GeneralLedgerEntry WHERE TenantId=@tenant AND AccountingPeriodId=@period;
ROLLBACK TRANSACTION;
