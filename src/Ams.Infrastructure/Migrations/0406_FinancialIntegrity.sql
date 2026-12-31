SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
CREATE TABLE Finance.IntegrityCase (
	CaseId uniqueidentifier NOT NULL DEFAULT NEWID() PRIMARY KEY,
	TenantId uniqueidentifier NOT NULL REFERENCES Core.Tenant(TenantId),
	Area nvarchar(100) NOT NULL, EntityId uniqueidentifier NOT NULL, Evidence nvarchar(max) NOT NULL,
	StatusCode varchar(12) NOT NULL DEFAULT 'Pending',
	CreatedDateUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId uniqueidentifier NOT NULL REFERENCES IAM.[User](UserId),
	ModifiedDateUtc datetime2 NULL, ModifiedByUserId uniqueidentifier NULL REFERENCES IAM.[User](UserId), IsDeleted bit NOT NULL DEFAULT 0,
	UNIQUE(TenantId,CaseId),
	CHECK ((StatusCode='Pending' AND ModifiedByUserId IS NULL) OR (StatusCode IN ('Review','Rejected','Closed') AND ModifiedByUserId IS NOT NULL AND ModifiedByUserId<>CreatedByUserId))
);
CREATE UNIQUE INDEX UX_FinancialOpen ON Finance.IntegrityCase(TenantId,Area,EntityId) WHERE StatusCode IN ('Pending','Review') AND IsDeleted=0;
CREATE TABLE Finance.IntegrityEvent (
	EventId uniqueidentifier NOT NULL DEFAULT NEWID() PRIMARY KEY,
	TenantId uniqueidentifier NOT NULL, CaseId uniqueidentifier NOT NULL,
	StatusCode varchar(12) NOT NULL CHECK(StatusCode IN ('Pending','Review','Rejected','Closed')),
	Reason nvarchar(1000) NOT NULL CHECK(LEN(TRIM(Reason))>0), Evidence nvarchar(max) NOT NULL,
	CreatedDateUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId uniqueidentifier NOT NULL REFERENCES IAM.[User](UserId),
	ModifiedDateUtc datetime2 NULL, ModifiedByUserId uniqueidentifier NULL, IsDeleted bit NOT NULL DEFAULT 0,
	FOREIGN KEY(TenantId,CaseId) REFERENCES Finance.IntegrityCase(TenantId,CaseId), UNIQUE(TenantId,CaseId,StatusCode)
);
GO
CREATE TRIGGER Finance.IntegrityHistory ON Finance.IntegrityEvent INSTEAD OF UPDATE, DELETE AS
BEGIN
	THROW 53600,'Financial decisions are append-only.',1;
END;
GO
CREATE VIEW Finance.IntegrityStatus AS
SELECT Code,Label FROM (VALUES ('Pending','Awaiting decision'),('Review','Approved for follow-up'),('Rejected','Rejected'),('Closed','Verified clear')) s(Code,Label);
GO
CREATE VIEW Finance.IntegrityFinding AS
WITH findings(TenantId,Area,EntityId,Detail) AS (
	SELECT TenantId,CONVERT(nvarchar(100),CONCAT('Source / ',SourceKind)),SourceId,
		CONVERT(nvarchar(max),CONCAT(Review,' · ',PolicyNumber,' ',SourceStatus,' ',CurrencyCode,' ',Amount,' related ',RelatedAmount,' · ',JournalEntryId,' ',ControlStatus,' ',PolicyId))
	FROM Finance.FinancialSourceReview WHERE Review IS NOT NULL AND SourceId IS NOT NULL
	UNION ALL SELECT TenantId,'Journal posting',JournalEntryId,CONCAT(EntryNumber,' ',ControlStatus,' ',EntryDate,' debit ',TotalDebit,' credit ',TotalCredit)
	FROM Finance.JournalControl WHERE StatusCode='Posted' AND ControlStatus<>'GL verified'
	UNION ALL SELECT j.TenantId,'Repeated posting source',j.JournalEntryId,CONCAT(j.EntryNumber,' ',j.EntryTypeCode,' source ',j.SourceEventId,' · ',j.TotalDebit)
	FROM Finance.JournalEntry j WHERE j.IsDeleted=0 AND j.StatusCode='Posted' AND EXISTS(SELECT 1 FROM Finance.JournalEntry d WHERE d.TenantId=j.TenantId AND d.SourceEventId=j.SourceEventId AND d.EntryTypeCode=j.EntryTypeCode AND d.JournalEntryId<>j.JournalEntryId AND d.StatusCode='Posted' AND d.IsDeleted=0)
	UNION ALL SELECT l.TenantId,'Journal line',l.JournalEntryLineId,CONCAT('Check journal, posting account or debit/credit: ',l.JournalEntryId,' ',l.ChartOfAccountId,' ',l.DebitAmount,' / ',l.CreditAmount)
	FROM Finance.JournalEntryLine l LEFT JOIN Finance.JournalEntry j ON j.TenantId=l.TenantId AND j.JournalEntryId=l.JournalEntryId AND j.IsDeleted=0
	LEFT JOIN Finance.ChartOfAccount a ON a.TenantId=l.TenantId AND a.ChartOfAccountId=l.ChartOfAccountId AND a.IsDeleted=0
	WHERE j.JournalEntryId IS NULL OR a.ChartOfAccountId IS NULL OR (j.StatusCode='Draft' AND (a.IsActive=0 OR a.IsPostable=0)) OR l.DebitAmount<0 OR l.CreditAmount<0 OR (l.DebitAmount>0 AND l.CreditAmount>0)
	UNION ALL SELECT g.TenantId,'GL projection',g.GeneralLedgerEntryId,CONCAT('Check posted line and period ',g.JournalEntryLineId,' ',g.AccountingPeriodId,' ',g.EntryDate,' ',g.DebitAmount,' / ',g.CreditAmount)
	FROM Finance.GeneralLedgerEntry g WHERE NOT EXISTS(SELECT 1 FROM Finance.JournalEntryLine l JOIN Finance.JournalEntry j ON j.TenantId=l.TenantId AND j.JournalEntryId=l.JournalEntryId AND j.IsDeleted=0 AND j.StatusCode='Posted'
	JOIN Finance.AccountingPeriod p ON p.TenantId=j.TenantId AND p.AccountingPeriodId=g.AccountingPeriodId AND p.IsDeleted=0 AND g.EntryDate BETWEEN p.StartDate AND p.EndDate
	JOIN Finance.ChartOfAccount a ON a.TenantId=l.TenantId AND a.ChartOfAccountId=l.ChartOfAccountId AND (a.CompanyId=g.CompanyId OR (a.CompanyId IS NULL AND g.CompanyId IS NULL))
	WHERE l.TenantId=g.TenantId AND l.JournalEntryLineId=g.JournalEntryLineId AND l.ChartOfAccountId=g.ChartOfAccountId AND j.EntryDate=g.EntryDate AND l.DebitAmount=g.DebitAmount AND l.CreditAmount=g.CreditAmount)
	UNION ALL SELECT p.TenantId,'Period overlap',p.AccountingPeriodId,CONCAT(p.PeriodCode,' ',p.StartDate,' to ',p.EndDate) FROM Finance.AccountingPeriod p
	WHERE p.IsDeleted=0 AND (p.StartDate>p.EndDate OR EXISTS(SELECT 1 FROM Finance.AccountingPeriod d WHERE d.TenantId=p.TenantId AND d.AccountingPeriodId<>p.AccountingPeriodId AND d.IsDeleted=0 AND d.StartDate<=p.EndDate AND d.EndDate>=p.StartDate))
	UNION ALL SELECT TenantId,'Trial balance',AccountingPeriodId,CONCAT(SnapshotDate,' debit ',SUM(DebitBalance),' credit ',SUM(CreditBalance)) FROM Finance.TrialBalanceSnapshot WHERE IsDeleted=0 AND AccountingPeriodId IS NOT NULL GROUP BY TenantId,AccountingPeriodId,SnapshotDate HAVING SUM(DebitBalance)<>SUM(CreditBalance)
	UNION ALL SELECT TenantId,'GL account parent',GLAccountId,CONCAT(AccountCode,' missing or circular parent ',ParentGLAccountId) FROM Finance.GLAccount a WHERE IsDeleted=0 AND ParentGLAccountId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Finance.GLAccount p WHERE p.TenantId=a.TenantId AND p.GLAccountId=a.ParentGLAccountId AND p.GLAccountId<>a.GLAccountId AND p.IsDeleted=0)
	UNION ALL SELECT TenantId,'Bank reconciliation',BankReconciliationId,CONCAT(BankStatementDate,' discrepancy ',Discrepancy,' adjusted ',BankBalance+OutstandingDeposits-OutstandingChecks,' book ',BookBalance) FROM Finance.BankReconciliation WHERE IsDeleted=0 AND StatusCode='Reconciled' AND (Discrepancy<>0 OR BankBalance+OutstandingDeposits-OutstandingChecks<>BookBalance)
	UNION ALL SELECT i.TenantId,'Billing invoice',i.InvoiceId,CONCAT(i.InvoiceNumber,' verify lines, tax and total: ',x.Lines,' net ',x.Net,' line tax ',x.Tax,' header tax ',i.TaxAmount,' total ',i.TotalAmount,' ',i.CurrencyCode,' ',i.StatusCode)
	FROM Billing.Invoice i CROSS APPLY(SELECT COUNT(*) Lines,SUM(l.LineAmount) Net,SUM(l.TaxAmount) Tax FROM Billing.InvoiceLine l WHERE l.InvoiceId=i.InvoiceId AND l.TenantId=i.TenantId AND l.IsDeleted=0) x
	WHERE i.IsDeleted=0 AND (x.Lines=0 OR x.Net+i.TaxAmount<>i.TotalAmount OR x.Tax<>i.TaxAmount)
	UNION ALL SELECT l.TenantId,'Invoice line parent',l.InvoiceLineId,CONCAT('Missing active invoice ',l.InvoiceId,' line ',l.[LineNo],' amount ',l.LineAmount) FROM Billing.InvoiceLine l WHERE l.IsDeleted=0 AND l.TenantId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Billing.Invoice i WHERE i.TenantId=l.TenantId AND i.InvoiceId=l.InvoiceId AND i.IsDeleted=0)
	UNION ALL SELECT i.TenantId,'Invoice account',i.InvoiceId,CONCAT(i.InvoiceNumber,' check account or policy ',i.AccountId,' ',i.PolicyId) FROM Billing.Invoice i WHERE i.IsDeleted=0 AND (NOT EXISTS(SELECT 1 FROM Client.Account a WHERE a.AccountId=i.AccountId AND a.TenantId=i.TenantId AND a.IsDeleted=0) OR (i.PolicyId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Submissions.BoundPolicy p WHERE p.TenantId=i.TenantId AND p.PolicyId=i.PolicyId AND p.AccountId=i.AccountId AND p.IsDeleted=0)))
	UNION ALL SELECT i.TenantId,'Finance invoice',i.InvoiceId,CONCAT(i.InvoiceNumber,' check account, date or balance ',i.AccountId,' ',i.InvoiceDate,' ',i.DueDate,' ',i.TotalAmount,' / ',i.BalanceAmount) FROM Finance.Invoice i WHERE i.IsDeleted=0 AND (i.DueDate<i.InvoiceDate OR (i.TotalAmount>=0 AND (i.BalanceAmount<0 OR i.BalanceAmount>i.TotalAmount)) OR NOT EXISTS(SELECT 1 FROM Client.Account a WHERE a.TenantId=i.TenantId AND a.AccountId=i.AccountId AND a.IsDeleted=0))
	UNION ALL SELECT p.TenantId,'Application parent',a.PaymentApplicationId,CONCAT('Check active payment and invoice for ',p.PaymentNumber,' ',a.AppliedAmount) FROM Billing.PaymentApplication a JOIN Billing.Payment p ON p.PaymentId=a.PaymentId WHERE p.IsDeleted=1 OR NOT EXISTS(SELECT 1 FROM Billing.Invoice i WHERE i.TenantId=p.TenantId AND i.InvoiceId=a.InvoiceId AND i.IsDeleted=0)
	UNION ALL SELECT a.TenantId,'Payment allocation',a.AgencyBillPaymentAllocationId,CONCAT('Check ownership, currency or parent ',a.PaymentId,' ',a.AgencyBillReceivableId,' ',a.AllocationAmount,' ',a.StatusCode) FROM Billing.AgencyBillPaymentAllocation a WHERE a.IsDeleted=0 AND NOT EXISTS(SELECT 1 FROM Billing.Payment p JOIN Billing.AgencyBillReceivable r ON r.TenantId=p.TenantId AND r.AccountId=p.AccountId AND r.CurrencyCode=p.CurrencyCode AND r.IsDeleted=0 WHERE p.TenantId=a.TenantId AND p.PaymentId=a.PaymentId AND p.IsDeleted=0 AND r.AgencyBillReceivableId=a.AgencyBillReceivableId)
	UNION ALL SELECT r.TenantId,'Agency bill',r.AgencyBillReceivableId,CONCAT(r.ReceivableNumber,' allocated ',r.AllocatedAmount,' net applications ',x.Net,' balance ',r.BalanceAmount) FROM Billing.AgencyBillReceivable r CROSS APPLY(SELECT COALESCE(SUM(CASE WHEN a.StatusCode='Applied' THEN a.AllocationAmount WHEN a.StatusCode='Reversed' THEN -a.AllocationAmount END),0) Net FROM Billing.AgencyBillPaymentAllocation a WHERE a.TenantId=r.TenantId AND a.AgencyBillReceivableId=r.AgencyBillReceivableId AND a.IsDeleted=0) x WHERE r.IsDeleted=0 AND x.Net<>r.AllocatedAmount
	UNION ALL SELECT TenantId,'Trust transaction',PremiumTrustTransactionId,CONCAT('Missing payment ',PaymentId,' ',TransactionDate,' ',Amount) FROM Billing.PremiumTrustTransaction t WHERE IsDeleted=0 AND PaymentId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Billing.Payment p WHERE p.TenantId=t.TenantId AND p.PaymentId=t.PaymentId AND p.IsDeleted=0)
	UNION ALL SELECT TenantId,'Settlement',PaymentSettlementBatchId,CONCAT('Gross ',GrossAmount,' fees ',FeeAmount,' net ',NetAmount) FROM Billing.PaymentSettlementBatch WHERE IsDeleted=0 AND GrossAmount-FeeAmount<>NetAmount
	UNION ALL SELECT TenantId,'AR aging',SnapshotId,CONCAT(SnapshotDate,' buckets ',CurrentAmount+Days30Amount+Days60Amount+Days90Amount+Days90PlusAmount,' total ',TotalOutstanding) FROM Billing.ArAgingSnapshot WHERE IsDeleted=0 AND CurrentAmount+Days30Amount+Days60Amount+Days90Amount+Days90PlusAmount<>TotalOutstanding
	UNION ALL SELECT TenantId,'Agency reconciliation',AgencyBillReconciliationId,CONCAT(ReconciliationNumber,' variance ',VarianceAmount,' ',StatusCode) FROM Billing.AgencyBillReconciliation WHERE IsDeleted=0 AND VarianceAmount<>0
	UNION ALL SELECT TenantId,'Premium finance',PremiumFinanceRequestId,CONCAT(RequestNumber,' premium ',PremiumAmount,' tax ',TaxAmount,' fees ',FeeAmount,' cost ',TotalCostAmount) FROM Billing.PremiumFinanceRequest WHERE IsDeleted=0 AND PremiumAmount+TaxAmount+FeeAmount<>TotalCostAmount
	UNION ALL SELECT TenantId,'Finance agreement',FinanceAgreementId,CONCAT(AgreementNumber,' check request ownership ',PremiumFinanceRequestId,' ',AccountId) FROM Billing.FinanceAgreement f WHERE IsDeleted=0 AND PremiumFinanceRequestId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Billing.PremiumFinanceRequest r WHERE r.TenantId=f.TenantId AND r.PremiumFinanceRequestId=f.PremiumFinanceRequestId AND r.AccountId=f.AccountId AND r.IsDeleted=0)
	UNION ALL SELECT TenantId,'AP invoice',ApInvoiceId,CONCAT(InvoiceNumber,' check vendor, dates and payment ',VendorId,' ',InvoiceDate,' ',DueDate,' ',AmountPaid,' / ',Amount,' tax ',TaxAmount) FROM Finance.ApInvoice i WHERE IsDeleted=0 AND (DueDate<InvoiceDate OR AmountPaid>Amount+TaxAmount OR NOT EXISTS(SELECT 1 FROM Finance.Vendor v WHERE v.TenantId=i.TenantId AND v.VendorId=i.VendorId AND v.IsDeleted=0))
	UNION ALL SELECT TenantId,'AP payment',ApPaymentId,CONCAT('Check invoice and vendor ',ApInvoiceId,' ',VendorId,' ',Amount) FROM Finance.ApPayment p WHERE IsDeleted=0 AND ApInvoiceId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Finance.ApInvoice i WHERE i.TenantId=p.TenantId AND i.ApInvoiceId=p.ApInvoiceId AND i.VendorId=p.VendorId AND i.IsDeleted=0)
	UNION ALL SELECT TenantId,'Deferred revenue',DeferredRevenueScheduleId,CONCAT('Recognized ',RecognizedAmount,' remaining ',RemainingAmount,' total ',TotalAmount,' ',StartDate,' to ',EndDate) FROM Finance.DeferredRevenueSchedule WHERE IsDeleted=0 AND (StartDate>EndDate OR RecognizedAmount+RemainingAmount<>TotalAmount)
	UNION ALL SELECT TenantId,'Cash receipt',CashReceiptEntryId,CONCAT('Check GL account ',GLAccountId,' ',Amount) FROM Finance.CashReceiptEntry c WHERE IsDeleted=0 AND GLAccountId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Finance.GLAccount g WHERE g.TenantId=c.TenantId AND g.GLAccountId=c.GLAccountId AND g.IsDeleted=0)
	UNION ALL SELECT TenantId,'Prebill',PrebillId,CONCAT(PrebillNumber,' check period ',PeriodStartDate,' to ',PeriodEndDate) FROM Billing.Prebill WHERE IsDeleted=0 AND PeriodStartDate>PeriodEndDate
	UNION ALL SELECT TenantId,'Expense',ExpenseId,CONCAT('Check account ',AccountId,' ',ExpenseDate,' ',ExpenseAmount) FROM Billing.Expense e WHERE IsDeleted=0 AND AccountId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Client.Account a WHERE a.TenantId=e.TenantId AND a.AccountId=e.AccountId AND a.IsDeleted=0)
	UNION ALL SELECT TenantId,'Policy accounting',PolicyAccountingStateId,CONCAT('Check linked policy, invoice and journal ',PolicyId,' ',InvoiceId,' ',JournalEntryId,' ',StatusCode) FROM Accounting.PolicyAccountingState s WHERE IsDeleted=0 AND (NOT EXISTS(SELECT 1 FROM Submissions.BoundPolicy p WHERE p.TenantId=s.TenantId AND p.PolicyId=s.PolicyId AND p.IsDeleted=0) OR (InvoiceId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Billing.Invoice i WHERE i.TenantId=s.TenantId AND i.PolicyId=s.PolicyId AND i.InvoiceId=s.InvoiceId AND i.IsDeleted=0)) OR (JournalEntryId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Finance.JournalEntry j WHERE j.TenantId=s.TenantId AND j.JournalEntryId=s.JournalEntryId AND j.PolicyId=s.PolicyId AND j.IsDeleted=0)))
	UNION ALL SELECT TenantId,'Endorsement posting',EndorsementPostingId,CONCAT('Check policy journal ',PolicyId,' ',JournalEntryId) FROM Accounting.EndorsementPosting e WHERE IsDeleted=0 AND JournalEntryId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Finance.JournalEntry j WHERE j.TenantId=e.TenantId AND j.JournalEntryId=e.JournalEntryId AND j.PolicyId=e.PolicyId AND j.IsDeleted=0)
	UNION ALL SELECT TenantId,'Carrier payable',CarrierPayableId,CONCAT(PayableNumber,' paid ',PaidAmount,' payable ',PayableAmount,' policy ',PolicyId) FROM Accounting.CarrierPayable c WHERE IsDeleted=0 AND (PaidAmount>PayableAmount OR NOT EXISTS(SELECT 1 FROM Submissions.BoundPolicy p WHERE p.TenantId=c.TenantId AND p.PolicyId=c.PolicyId AND p.CarrierId=c.CarrierId AND p.IsDeleted=0))
	UNION ALL SELECT TenantId,'Commission payable',CommissionPayableId,CONCAT(PayableNumber,' check transaction ',CommissionTransactionId,' ',NetPayableAmount) FROM Commission.CommissionPayable c WHERE IsDeleted=0 AND CommissionTransactionId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Commission.CommissionTransaction t WHERE t.TenantId=c.TenantId AND t.TransactionId=c.CommissionTransactionId AND t.PayeeId=c.PayeeId AND t.IsDeleted=0)
)
SELECT TenantId,Area,EntityId,STRING_AGG(CONVERT(nvarchar(max),Detail),N' | ') WITHIN GROUP(ORDER BY Detail) Evidence
FROM findings GROUP BY TenantId,Area,EntityId;
