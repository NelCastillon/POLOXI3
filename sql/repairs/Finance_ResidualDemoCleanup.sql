-- Run only inside a caller-owned transaction, first under rollback. Not a migration.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME()<>N'AmsPoloxi' OR @@TRANCOUNT<>1 THROW 52860,'Expected AmsPoloxi and an outer transaction.',1;
DECLARE @tenant uniqueidentifier='00000000-0000-0000-0000-000000000001',@batch uniqueidentifier=NEWID(),@now datetime2=SYSUTCDATETIME();
SELECT j.* INTO #drafts FROM Finance.JournalEntry j WITH(UPDLOCK,HOLDLOCK)
WHERE TenantId=@tenant AND IsDeleted=0 AND StatusCode='Draft' AND CreatedDateUtc='2026-04-26T03:43:53.0433333'
 AND CreatedByUserId IS NULL AND ModifiedDateUtc IS NULL AND ModifiedByUserId IS NULL AND SourceEventId IS NULL AND EntryTypeCode IS NULL AND PolicyId IS NULL AND PolicyTermId IS NULL AND TotalDebit=TotalCredit
 AND ((JournalEntryId='57D4D445-20E7-4753-AF20-D93327E5A71B' AND EntryNumber='JE-2024-0003' AND EntryDate='20260421' AND TotalDebit=4700 AND Description='Record accounts payable for vendor invoices')
 OR (JournalEntryId='8CAB52DE-191E-4CAB-AFF6-EE7D0CDD9502' AND EntryNumber='JE-2024-0004' AND EntryDate='20260426' AND TotalDebit=12500 AND Description='Cash receipt from customer payment'));
IF @@ROWCOUNT<>2 THROW 52861,'Draft fingerprints changed.',1;
IF EXISTS(SELECT 1 FROM #drafts d WHERE EXISTS(SELECT 1 FROM Finance.JournalEntryLine WITH(HOLDLOCK) WHERE JournalEntryId=d.JournalEntryId)
 OR EXISTS(SELECT 1 FROM Finance.JournalEntry WITH(HOLDLOCK) WHERE SourceEventId=d.JournalEntryId)
 OR EXISTS(SELECT 1 FROM Finance.DeferredRevenueRecognition WITH(HOLDLOCK) WHERE JournalEntryId=d.JournalEntryId)
 OR EXISTS(SELECT 1 FROM Commission.CommissionAccrualEntry WITH(HOLDLOCK) WHERE JournalEntryId=d.JournalEntryId)
 OR EXISTS(SELECT 1 FROM Accounting.PolicyAccountingState WITH(HOLDLOCK) WHERE JournalEntryId=d.JournalEntryId)
 OR EXISTS(SELECT 1 FROM Accounting.EndorsementPosting WITH(HOLDLOCK) WHERE JournalEntryId=d.JournalEntryId)
 OR EXISTS(SELECT 1 FROM Billing.EndorsementCredit WITH(HOLDLOCK) WHERE JournalEntryId=d.JournalEntryId)
 OR EXISTS(SELECT 1 FROM Billing.EndorsementCreditAllocation WITH(HOLDLOCK) WHERE d.JournalEntryId IN (JournalEntryId,ReversalJournalEntryId))) THROW 52862,'Linked draft found.',1;
SELECT b.* INTO #banks FROM Finance.BankReconciliation b WITH(UPDLOCK,HOLDLOCK)
WHERE TenantId=@tenant AND IsDeleted=0 AND StatusCode='Reconciled' AND CreatedDateUtc='2026-04-26T03:47:24.8500000' AND CreatedByUserId IS NULL AND ModifiedDateUtc IS NULL AND ModifiedByUserId IS NULL AND Discrepancy=0
 AND ((BankReconciliationId='9A168DEC-1531-4854-AB4C-47C9C09AE73B' AND BankName='First National Bank - Payroll' AND BankAccountNumber='98765432' AND BankStatementDate='20260425' AND BankBalance=50000 AND BookBalance=50000 AND OutstandingDeposits=0 AND OutstandingChecks=0)
 OR (BankReconciliationId='188A7CB4-615D-41BD-9631-C359FC8541C4' AND BankName='First National Bank - Operating' AND BankAccountNumber='12345679' AND BankStatementDate='20260423' AND BankBalance=125000 AND BookBalance=124300 AND OutstandingDeposits=2500 AND OutstandingChecks=3200));
IF @@ROWCOUNT<>2 THROW 52863,'Bank fingerprints changed.',1;
IF EXISTS(SELECT 1 FROM #banks b JOIN Finance.BankAccount a WITH(HOLDLOCK) ON a.TenantId=b.TenantId AND (a.BankName=b.BankName OR RIGHT(a.MaskedAccountNumber,4)=RIGHT(b.BankAccountNumber,4))) THROW 52864,'Possible bank dependency.',1;
IF EXISTS(SELECT 1 FROM Audit.AuditLegalHold WITH(HOLDLOCK) WHERE TenantId=@tenant AND StatusCode=N'Active'
 AND StartUtc<=@now AND (EndUtc IS NULL OR EndUtc>@now)
 AND (EntityId IN (SELECT JournalEntryId FROM #drafts UNION ALL SELECT BankReconciliationId FROM #banks)
 OR (EntityId IS NULL AND (EntityName IS NULL OR EntityName IN (N'Finance',N'JournalEntry',N'Finance.JournalEntry',N'BankReconciliation',N'Finance.BankReconciliation')))))
 THROW 52865,'Check legal holds.',1;
UPDATE j SET IsDeleted=1,ModifiedDateUtc=@now FROM Finance.JournalEntry j JOIN #drafts d ON d.JournalEntryId=j.JournalEntryId WHERE j.TenantId=@tenant AND j.StatusCode='Draft';
IF @@ROWCOUNT<>2 THROW 52866,'Draft update failed.',1;
UPDATE b SET IsDeleted=1,ModifiedDateUtc=@now FROM Finance.BankReconciliation b JOIN #banks d ON d.BankReconciliationId=b.BankReconciliationId WHERE b.TenantId=@tenant;
IF @@ROWCOUNT<>2 THROW 52867,'Bank update failed.',1;
INSERT Audit.AuditLog(AuditLogId,TenantId,EntityName,EntityId,EventTypeCode,ActionName,PerformedDateUtc,CorrelationId,SourceName,ChangeComment,IsSystemGenerated,CreatedDateUtc,OldValues,NewValues,IsDeleted)
SELECT NEWID(),@tenant,x.EntityName,x.Id,'Update','Retire matching finance demo records',@now,@batch,'SQL maintenance',CONCAT('Unlinked legacy 02_Finance_SeedData.sql records; SQL login: ',ORIGINAL_LOGIN()),1,@now,
 (SELECT CAST(0 AS bit) IsDeleted,CAST(NULL AS datetime2) ModifiedDateUtc FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER),
 (SELECT CAST(1 AS bit) IsDeleted,@now ModifiedDateUtc FOR JSON PATH,WITHOUT_ARRAY_WRAPPER),0
FROM (SELECT 'Finance.JournalEntry' EntityName,JournalEntryId Id FROM #drafts UNION ALL SELECT 'Finance.BankReconciliation',BankReconciliationId FROM #banks) x;
IF (SELECT COUNT(*) FROM Audit.AuditLog WHERE CorrelationId=@batch AND ISJSON(OldValues)=1 AND ISJSON(NewValues)=1)<>4 THROW 52868,'Missing audit rows.',1;
SELECT @batch AS AuditCorrelationId;
