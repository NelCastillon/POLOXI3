IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('Finance.GeneralLedgerEntry') AND name='UX_GeneralLedgerEntry_Line')
	CREATE UNIQUE INDEX UX_GeneralLedgerEntry_Line ON Finance.GeneralLedgerEntry(JournalEntryLineId);
GO
CREATE OR ALTER PROCEDURE Finance.PostJournalToLedger @TenantId uniqueidentifier, @JournalId uniqueidentifier
AS
BEGIN
	SET NOCOUNT ON;
	IF @@TRANCOUNT=0 THROW 52700,'Ledger posting requires a journal transaction.',1;
	DECLARE @date date,@period uniqueidentifier,@debit decimal(38,4),@credit decimal(38,4),@policy uniqueidentifier;
	SELECT @date=EntryDate,@debit=TotalDebit,@credit=TotalCredit,@policy=PolicyId
	FROM Finance.JournalEntry WITH(UPDLOCK,HOLDLOCK)
	WHERE TenantId=@TenantId AND JournalEntryId=@JournalId AND IsDeleted=0 AND StatusCode=N'Posted';
	IF @date IS NULL THROW 52701,'Posted journal not found.',1;
	IF @debit<=0 OR @debit<>@credit THROW 52702,'Journal must have positive and balanced totals.',1;
	SELECT @period=AccountingPeriodId FROM Finance.AccountingPeriod WITH(UPDLOCK,HOLDLOCK)
	WHERE TenantId=@TenantId AND IsDeleted=0 AND @date BETWEEN StartDate AND EndDate;
	IF @@ROWCOUNT<>1 OR NOT EXISTS (SELECT 1 FROM Finance.AccountingPeriod WHERE TenantId=@TenantId AND AccountingPeriodId=@period AND StatusCode=N'Open')
		THROW 52703,'Posting requires exactly one open period for this date.',1;
	SELECT l.JournalEntryLineId,l.ChartOfAccountId,l.DebitAmount,l.CreditAmount,a.CompanyId,a.CurrencyCode
	INTO #PostingLines
	FROM Finance.JournalEntryLine l WITH(UPDLOCK,HOLDLOCK)
	JOIN Finance.ChartOfAccount a WITH(HOLDLOCK) ON a.ChartOfAccountId=l.ChartOfAccountId AND a.TenantId=@TenantId AND a.IsDeleted=0 AND a.IsActive=1 AND a.IsPostable=1
	WHERE l.JournalEntryId=@JournalId AND l.TenantId=@TenantId AND (l.PolicyId IS NULL OR l.PolicyId=@policy)
	  AND ((l.DebitAmount>0 AND l.CreditAmount=0) OR (l.CreditAmount>0 AND l.DebitAmount=0));
	IF (SELECT COUNT(*) FROM #PostingLines)<>(SELECT COUNT(*) FROM Finance.JournalEntryLine WHERE JournalEntryId=@JournalId)
	   OR NOT EXISTS (SELECT 1 FROM #PostingLines HAVING SUM(DebitAmount)=@debit AND SUM(CreditAmount)=@credit)
	   OR EXISTS (SELECT 1 FROM #PostingLines GROUP BY CompanyId HAVING SUM(DebitAmount)<>SUM(CreditAmount))
	   OR (SELECT COUNT(DISTINCT CurrencyCode) FROM #PostingLines)>1
		THROW 52704,'Check journal lines, ownership, posting accounts, currency and totals.',1;
	IF EXISTS (SELECT 1 FROM #PostingLines l JOIN Finance.GeneralLedgerEntry g WITH(UPDLOCK,HOLDLOCK) ON g.JournalEntryLineId=l.JournalEntryLineId
		WHERE g.TenantId<>@TenantId OR g.ChartOfAccountId<>l.ChartOfAccountId OR g.EntryDate<>@date OR g.AccountingPeriodId IS NULL OR g.AccountingPeriodId<>@period OR g.DebitAmount<>l.DebitAmount OR g.CreditAmount<>l.CreditAmount)
		THROW 52705,'Existing GL entry conflicts with this journal. Use a reversal.',1;
	INSERT Finance.GeneralLedgerEntry(GeneralLedgerEntryId,TenantId,CompanyId,ChartOfAccountId,AccountingPeriodId,JournalEntryLineId,EntryDate,DebitAmount,CreditAmount,CreatedDateUtc)
	SELECT NEWID(),@TenantId,l.CompanyId,l.ChartOfAccountId,@period,l.JournalEntryLineId,@date,l.DebitAmount,l.CreditAmount,SYSUTCDATETIME()
	FROM #PostingLines l WHERE NOT EXISTS (SELECT 1 FROM Finance.GeneralLedgerEntry g WITH(UPDLOCK,HOLDLOCK) WHERE g.JournalEntryLineId=l.JournalEntryLineId);
END;
GO
CREATE OR ALTER TRIGGER Finance.TR_JournalLines_GL ON Finance.JournalEntryLine AFTER INSERT,UPDATE,DELETE AS
BEGIN
	SET NOCOUNT ON;
	IF EXISTS (SELECT 1 FROM deleted d JOIN Finance.JournalEntry j ON j.JournalEntryId=d.JournalEntryId WHERE j.StatusCode=N'Posted')
		THROW 52706,'Posted lines are immutable. Use a reversal.',1;
	DECLARE @tenant uniqueidentifier,@id uniqueidentifier;
	DECLARE journals CURSOR LOCAL FAST_FORWARD FOR SELECT DISTINCT j.TenantId,j.JournalEntryId FROM inserted i JOIN Finance.JournalEntry j ON j.JournalEntryId=i.JournalEntryId WHERE j.StatusCode=N'Posted' ORDER BY j.TenantId,j.JournalEntryId;
	OPEN journals; FETCH NEXT FROM journals INTO @tenant,@id;
	WHILE @@FETCH_STATUS=0
	BEGIN
		EXEC Finance.PostJournalToLedger @tenant,@id;
		FETCH NEXT FROM journals INTO @tenant,@id;
	END;
	CLOSE journals; DEALLOCATE journals;
END;
GO
CREATE OR ALTER TRIGGER Finance.TR_JournalStatus_GL ON Finance.JournalEntry AFTER UPDATE,DELETE AS
BEGIN
	SET NOCOUNT ON;
	IF EXISTS (SELECT 1 FROM deleted WHERE StatusCode=N'Posted') THROW 52707,'Posted journals are immutable. Use a reversal.',1;
	DECLARE @tenant uniqueidentifier,@id uniqueidentifier;
	DECLARE journals CURSOR LOCAL FAST_FORWARD FOR SELECT TenantId,JournalEntryId FROM inserted WHERE StatusCode=N'Posted' ORDER BY TenantId,JournalEntryId;
	OPEN journals; FETCH NEXT FROM journals INTO @tenant,@id;
	WHILE @@FETCH_STATUS=0
	BEGIN
		EXEC Finance.PostJournalToLedger @tenant,@id;
		FETCH NEXT FROM journals INTO @tenant,@id;
	END;
	CLOSE journals; DEALLOCATE journals;
END;
GO
CREATE OR ALTER VIEW Finance.JournalControl AS
SELECT j.TenantId,j.JournalEntryId,j.PolicyId,j.PolicyTermId,j.SourceEventId,j.EntryTypeCode,j.EntryNumber,j.EntryDate,j.TotalDebit,j.TotalCredit,j.StatusCode,
	CASE WHEN j.StatusCode<>N'Posted' THEN j.StatusCode
		 WHEN x.Lines=0 THEN N'Missing journal lines'
		 WHEN x.Debits<>j.TotalDebit OR x.Credits<>j.TotalCredit OR j.TotalDebit<>j.TotalCredit OR j.TotalDebit<=0 THEN N'Unbalanced journal'
		 WHEN x.Matched<>x.Lines THEN N'GL mismatch'
		 ELSE N'GL verified' END AS ControlStatus
FROM Finance.JournalEntry j
CROSS APPLY (SELECT COUNT(*) AS Lines,SUM(l.DebitAmount) AS Debits,SUM(l.CreditAmount) AS Credits,
	COUNT(CASE WHEN g.ChartOfAccountId=l.ChartOfAccountId AND g.DebitAmount=l.DebitAmount AND g.CreditAmount=l.CreditAmount AND p.AccountingPeriodId IS NOT NULL THEN 1 END) AS Matched
	FROM Finance.JournalEntryLine l LEFT JOIN Finance.GeneralLedgerEntry g ON g.JournalEntryLineId=l.JournalEntryLineId AND g.TenantId=j.TenantId AND l.TenantId=j.TenantId AND g.EntryDate=j.EntryDate
	LEFT JOIN Finance.AccountingPeriod p ON p.TenantId=g.TenantId AND p.AccountingPeriodId=g.AccountingPeriodId AND g.EntryDate BETWEEN p.StartDate AND p.EndDate AND p.IsDeleted=0
	WHERE l.JournalEntryId=j.JournalEntryId) x
WHERE j.IsDeleted=0;
GO
CREATE OR ALTER PROCEDURE Finance.CaptureTrialBalance @TenantId uniqueidentifier,@UserId uniqueidentifier
AS
BEGIN
	SET NOCOUNT ON; SET XACT_ABORT ON;
	SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
	BEGIN TRANSACTION;
	DECLARE @date date=CONVERT(date,SYSUTCDATETIME()),@period uniqueidentifier;
	SELECT @period=AccountingPeriodId FROM Finance.AccountingPeriod WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND IsDeleted=0 AND @date BETWEEN StartDate AND EndDate;
	IF @@ROWCOUNT<>1 OR NOT EXISTS(SELECT 1 FROM Finance.AccountingPeriod WHERE TenantId=@TenantId AND AccountingPeriodId=@period AND StatusCode=N'Open') THROW 52708,'An open, unambiguous current period is required.',1;
	IF EXISTS(SELECT 1 FROM Finance.JournalControl WHERE TenantId=@TenantId AND EntryDate<=@date AND StatusCode=N'Posted' AND ControlStatus<>N'GL verified') THROW 52709,'Resolve posted journal exceptions before creating a trial balance.',1;
	IF EXISTS(SELECT 1 FROM Finance.GeneralLedgerEntry g
		LEFT JOIN Finance.JournalEntryLine l ON l.TenantId=g.TenantId AND l.JournalEntryLineId=g.JournalEntryLineId
		LEFT JOIN Finance.JournalControl j ON j.TenantId=l.TenantId AND j.JournalEntryId=l.JournalEntryId AND j.ControlStatus=N'GL verified'
		LEFT JOIN Finance.ChartOfAccount a ON a.TenantId=g.TenantId AND a.ChartOfAccountId=g.ChartOfAccountId
		WHERE g.TenantId=@TenantId AND g.EntryDate<=@date AND (j.JournalEntryId IS NULL OR a.ChartOfAccountId IS NULL))
		THROW 52713,'Resolve orphaned ledger entries before capture.',1;
	SELECT a.ChartOfAccountId,a.AccountCode,a.CurrencyCode, SUM(g.DebitAmount-g.CreditAmount) AS Net
	INTO #Balances FROM Finance.GeneralLedgerEntry g
	JOIN Finance.ChartOfAccount a ON a.TenantId=g.TenantId AND a.ChartOfAccountId=g.ChartOfAccountId
	WHERE g.TenantId=@TenantId AND g.EntryDate<=@date GROUP BY a.ChartOfAccountId,a.AccountCode,a.CurrencyCode;
	IF NOT EXISTS(SELECT 1 FROM #Balances) THROW 52710,'No posted ledger lines are available.',1;
	IF (SELECT SUM(Net) FROM #Balances)<>0 OR (SELECT COUNT(DISTINCT CurrencyCode) FROM #Balances)>1 OR EXISTS(
		SELECT 1 FROM #Balances b WHERE (SELECT COUNT(*) FROM Finance.GLAccount a WHERE a.TenantId=@TenantId AND a.AccountCode=b.AccountCode AND a.IsDeleted=0)<>1)
		OR EXISTS(SELECT 1 FROM #Balances GROUP BY AccountCode HAVING COUNT(*)>1) THROW 52711,'Resolve currency, GL account mapping or ledger imbalance before capture.',1;
	IF EXISTS(SELECT 1 FROM Finance.TrialBalanceSnapshot WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND SnapshotDate=@date AND IsDeleted=0) THROW 52712,'A snapshot already exists for this date. No records changed.',1;
	INSERT Finance.TrialBalanceSnapshot(TrialBalanceSnapshotId,TenantId,SnapshotDate,AccountingPeriodId,GLAccountId,AccountCode,AccountName,DebitBalance,CreditBalance,NetBalance,CreatedDateUtc,CreatedByUserId,IsDeleted)
	SELECT NEWID(),@TenantId,@date,@period,a.GLAccountId,a.AccountCode,a.AccountName,IIF(b.Net>0,b.Net,0),IIF(b.Net<0,-b.Net,0),b.Net,SYSUTCDATETIME(),@UserId,0
	FROM #Balances b JOIN Finance.GLAccount a ON a.TenantId=@TenantId AND a.AccountCode=b.AccountCode AND a.IsDeleted=0;
	DECLARE @created int=@@ROWCOUNT;
	COMMIT; SELECT @created;
END;
GO
CREATE OR ALTER VIEW Finance.PolicyMoneyTrail AS
WITH sources AS (
	SELECT b.TenantId,b.PolicyId,b.PolicyBindTransactionId AS SourceId,N'Binding' AS SourceKind,b.BindStatusCode AS SourceStatus,
		b.FinalPremium AS Amount,b.DownPaymentAmount AS RelatedAmount,s.CurrencyCode,s.JournalEntryId,
		CASE WHEN b.PolicyId IS NULL THEN N'No linked policy'
			 WHEN p.PolicyId IS NULL OR p.PolicyBindTransactionId IS NULL OR p.PolicyBindTransactionId<>b.PolicyBindTransactionId THEN N'Check policy link'
			 WHEN b.BindStatusCode<>N'Bound' THEN N'Not bound'
			 WHEN e.PolicyCreatedEventId IS NULL THEN N'Missing accounting event'
			 WHEN s.PolicyAccountingStateId IS NULL THEN N'Accounting pending'
			 WHEN b.FinalPremium IS NULL OR b.FinalPremium<>s.PremiumAmount THEN N'Check final premium'
			 WHEN b.DownPaymentAmount>0 THEN N'Confirm down payment receipt' END AS Review,
		CAST(0 AS bit) AS IsCommission
	FROM Submissions.PolicyBindTransaction b
	LEFT JOIN Submissions.BoundPolicy p ON p.TenantId=b.TenantId AND p.PolicyId=b.PolicyId AND p.AccountId=b.AccountId AND p.CarrierId=b.CarrierId AND p.IsDeleted=0
	LEFT JOIN Accounting.PolicyCreatedEvent e ON e.TenantId=b.TenantId AND e.PolicyId=p.PolicyId AND e.PolicyBindTransactionId=b.PolicyBindTransactionId AND e.IsDeleted=0
	LEFT JOIN Accounting.PolicyAccountingState s ON s.TenantId=e.TenantId AND s.PolicyCreatedEventId=e.PolicyCreatedEventId AND s.PolicyId=e.PolicyId AND s.PolicyTermId=e.PolicyTermId AND s.IsDeleted=0
	WHERE b.IsDeleted=0
	UNION ALL
	SELECT t.TenantId,t.PolicyId,t.PolicyTransactionId,t.TransactionTypeCode,t.TransactionStatusCode,t.TotalCostChange,t.PremiumChange,ep.CurrencyCode,ep.JournalEntryId,
		CASE WHEN ep.EndorsementPostingId IS NULL THEN N'No explicit transaction journal link' END,0
	FROM Policy.PolicyTransaction t
	LEFT JOIN Policy.PolicyEndorsement en ON en.TenantId=t.TenantId AND en.PolicyId=t.PolicyId AND en.PolicyTransactionId=t.PolicyTransactionId AND en.IsDeleted=0
	LEFT JOIN Accounting.EndorsementPosting ep ON ep.TenantId=t.TenantId AND ep.PolicyId=t.PolicyId AND ep.EndorsementId=en.EndorsementId AND ep.IsDeleted=0
	WHERE t.IsDeleted=0 AND (t.PremiumChange<>0 OR t.TotalCostChange<>0 OR t.FeesChange<>0 OR t.TaxesChange<>0 OR t.SurchargesChange<>0)
	UNION ALL
	SELECT i.TenantId,i.PolicyId,i.InvoiceId,N'Invoice',i.StatusCode,i.TotalAmount,i.BalanceAmount,i.CurrencyCode,s.JournalEntryId,
		CASE WHEN s.InvoiceAmount<>i.TotalAmount OR s.CurrencyCode<>i.CurrencyCode THEN N'Check invoice amount or currency' END,0
	FROM Billing.Invoice i LEFT JOIN Accounting.PolicyAccountingState s ON s.TenantId=i.TenantId AND s.InvoiceId=i.InvoiceId AND s.PolicyId=i.PolicyId AND s.PolicyTermId=i.PolicyTermId AND s.IsDeleted=0
	WHERE i.IsDeleted=0
	UNION ALL
	SELECT a.TenantId,r.PolicyId,a.AgencyBillPaymentAllocationId,j.EntryTypeCode,a.StatusCode,a.AllocationAmount,NULL,r.CurrencyCode,j.JournalEntryId,
		CASE WHEN p.PaymentId IS NULL OR p.CurrencyCode<>r.CurrencyCode THEN N'Check payment ownership or currency' WHEN ABS(a.AllocationAmount)<>j.TotalDebit THEN N'Check allocation amount' END,0
	FROM Billing.AgencyBillPaymentAllocation a JOIN Billing.AgencyBillReceivable r ON r.TenantId=a.TenantId AND r.AgencyBillReceivableId=a.AgencyBillReceivableId AND r.IsDeleted=0
	LEFT JOIN Billing.Payment p ON p.TenantId=a.TenantId AND p.PaymentId=a.PaymentId AND p.AccountId=r.AccountId AND p.IsDeleted=0
	LEFT JOIN Finance.JournalEntry j ON j.TenantId=a.TenantId AND j.PolicyId=r.PolicyId AND j.SourceEventId=a.AgencyBillPaymentAllocationId AND j.EntryTypeCode IN(N'PaymentAllocation',N'PaymentAllocationReversal') AND j.IsDeleted=0
	WHERE a.IsDeleted=0
	UNION ALL
	SELECT c.TenantId,c.PolicyId,c.CarrierPayableId,N'Carrier payable',c.StatusCode,c.PayableAmount,c.PaidAmount,c.CurrencyCode,j.JournalEntryId,
		CASE WHEN c.PaidAmount=0 THEN N'Awaiting remittance' WHEN c.PaidAmount<>j.TotalDebit THEN N'Check remittance amount' END,0
	FROM Accounting.CarrierPayable c LEFT JOIN Finance.JournalEntry j ON j.TenantId=c.TenantId AND j.PolicyId=c.PolicyId AND j.SourceEventId=c.CarrierPayableId AND j.EntryTypeCode=N'CarrierRemittance' AND j.IsDeleted=0 WHERE c.IsDeleted=0
	UNION ALL
	SELECT c.TenantId,c.PolicyId,c.CommissionExpectedReceivableId,N'Commission receivable',c.StatusCode,c.ExpectedCommissionAmount,c.ReceivedCommissionAmount,c.CurrencyCode,s.JournalEntryId,
		CASE WHEN s.CommissionAmount<>c.ExpectedCommissionAmount OR s.CurrencyCode<>c.CurrencyCode THEN N'Check commission terms'
		WHEN c.ReceivedCommissionAmount<>c.ReconciledCommissionAmount THEN N'Unreconciled commission receipt'
		WHEN c.ExpectedCommissionAmount<>c.ReceivedCommissionAmount THEN N'Outstanding commission' END,1
	FROM Commission.CommissionExpectedReceivable c LEFT JOIN Accounting.PolicyAccountingState s ON s.TenantId=c.TenantId AND s.PolicyId=c.PolicyId AND s.CommissionExpectedReceivableId=c.CommissionExpectedReceivableId AND s.PolicyCreatedEventId=c.PolicyCreatedEventId AND s.IsDeleted=0 WHERE c.IsDeleted=0
	UNION ALL
	SELECT x.TenantId,x.PolicyId,x.PolicyCommissionSplitId,CONCAT(N'Split: ',x.PayeeTypeCode),x.StatusCode,x.SplitAmount,NULL,s.CurrencyCode,NULL,
		CASE WHEN SUM(x.SplitAmount) OVER(PARTITION BY x.TenantId,x.PolicyCreatedEventId)<>s.CommissionAmount THEN N'Split total mismatch' ELSE N'Allocation only' END,1
	FROM Accounting.PolicyCommissionSplit x LEFT JOIN Accounting.PolicyAccountingState s ON s.TenantId=x.TenantId AND s.PolicyId=x.PolicyId AND s.PolicyCreatedEventId=x.PolicyCreatedEventId AND s.IsDeleted=0 WHERE x.IsDeleted=0
	UNION ALL
	SELECT a.TenantId,p.PolicyId,a.AccrualEntryId,N'Commission accrual',a.StatusCode,a.AccruedAmount,a.ReversedAmount,NULL,a.JournalEntryId,
		CASE WHEN t.TransactionId IS NULL THEN N'Missing commission transaction' END,1
	FROM Commission.CommissionAccrualEntry a LEFT JOIN Commission.CommissionTransaction t ON t.TenantId=a.TenantId AND t.TransactionId=a.TransactionId AND t.IsDeleted=0
	LEFT JOIN Submissions.BoundPolicy p ON p.TenantId=t.TenantId AND t.SourceEntityName=N'Policy' AND p.PolicyId=t.SourceEntityId AND p.IsDeleted=0 WHERE a.IsDeleted=0
	UNION ALL
	SELECT t.TenantId,p.PolicyId,t.TransactionId,N'Commission transaction',t.StatusCode,t.CommissionAmount,NULL,NULL,NULL,
		CASE WHEN t.PayoutId IS NULL THEN N'No payout linked' WHEN pay.PayoutId IS NULL THEN N'Check payout link' ELSE CONCAT(N'Payout: ',pay.StatusCode) END,1
	FROM Commission.CommissionTransaction t LEFT JOIN Commission.CommissionPayout pay ON pay.TenantId=t.TenantId AND pay.PayoutId=t.PayoutId AND pay.PayeeId=t.PayeeId AND pay.IsDeleted=0
	LEFT JOIN Submissions.BoundPolicy p ON p.TenantId=t.TenantId AND t.SourceEntityName=N'Policy' AND p.PolicyId=t.SourceEntityId AND p.IsDeleted=0 WHERE t.IsDeleted=0
)
SELECT s.TenantId,p.PolicyId,p.PolicyNumber,s.SourceId,COALESCE(s.SourceKind,N'Payment allocation') AS SourceKind,s.SourceStatus,s.Amount,s.RelatedAmount,s.CurrencyCode,
	j.EntryNumber,j.JournalEntryId,j.ControlStatus,s.Review,s.IsCommission
FROM sources s LEFT JOIN Submissions.BoundPolicy p ON p.TenantId=s.TenantId AND p.PolicyId=s.PolicyId AND p.IsDeleted=0
LEFT JOIN Finance.JournalControl j ON j.TenantId=s.TenantId AND j.JournalEntryId=s.JournalEntryId AND (j.PolicyId=s.PolicyId OR (j.PolicyId IS NULL AND s.PolicyId IS NULL))
UNION ALL
SELECT j.TenantId,p.PolicyId,p.PolicyNumber,j.JournalEntryId,N'Journal',j.StatusCode,j.TotalDebit,j.TotalCredit,NULL,j.EntryNumber,j.JournalEntryId,j.ControlStatus,NULL,0
FROM Finance.JournalControl j LEFT JOIN Submissions.BoundPolicy p ON p.TenantId=j.TenantId AND p.PolicyId=j.PolicyId AND p.IsDeleted=0;
GO
CREATE OR ALTER TRIGGER Finance.TR_PeriodClose_GL ON Finance.AccountingPeriod AFTER UPDATE AS
BEGIN
	SET NOCOUNT ON;
	IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.AccountingPeriodId=i.AccountingPeriodId
		JOIN Finance.JournalControl j WITH(HOLDLOCK) ON j.TenantId=i.TenantId AND j.EntryDate BETWEEN i.StartDate AND i.EndDate
		WHERE i.StatusCode IN (N'Closed',N'Locked') AND i.StatusCode<>d.StatusCode AND j.StatusCode=N'Posted' AND j.ControlStatus<>N'GL verified')
		THROW 52714,'Resolve posted journal exceptions before closing the period.',1;
END;
