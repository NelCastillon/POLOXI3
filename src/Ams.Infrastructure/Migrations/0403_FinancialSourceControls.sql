CREATE OR ALTER VIEW Finance.FinancialSourceReview AS
SELECT TenantId,PolicyId,PolicyNumber,SourceId,SourceKind,SourceStatus,Amount,RelatedAmount,CurrencyCode,EntryNumber,JournalEntryId,ControlStatus,Review,IsCommission
FROM Finance.PolicyMoneyTrail
UNION ALL
SELECT p.TenantId,NULL,NULL,p.PayoutId,N'Commission payout',p.StatusCode,p.TotalAmount,x.LinkedAmount,NULL,j.EntryNumber,j.JournalEntryId,j.ControlStatus,
	CASE WHEN x.LinkedAmount IS NULL THEN N'No linked commission transactions'
		  WHEN x.LinkedAmount<>p.TotalAmount OR EXISTS(SELECT 1 FROM Commission.CommissionTransaction t WHERE t.TenantId=p.TenantId AND t.PayoutId=p.PayoutId AND t.IsDeleted=0 AND (t.PayeeId IS NULL OR p.PayeeId IS NULL OR t.PayeeId<>p.PayeeId)) THEN N'Check payee and payout total'
		 WHEN j.JournalEntryId IS NULL THEN N'No payout journal linked'
		 WHEN j.TotalDebit<>p.TotalAmount THEN N'Payout journal amount mismatch' END,1
FROM Commission.CommissionPayout p
OUTER APPLY (SELECT SUM(t.CommissionAmount) LinkedAmount
	FROM Commission.CommissionTransaction t WHERE t.TenantId=p.TenantId AND t.PayoutId=p.PayoutId AND t.IsDeleted=0) x
LEFT JOIN Finance.JournalControl j ON j.TenantId=p.TenantId AND j.SourceEventId=p.PayoutId AND j.EntryTypeCode=N'CommissionPayout'
WHERE p.IsDeleted=0
UNION ALL
SELECT p.TenantId,NULL,NULL,p.PaymentId,N'Payment',p.StatusCode,p.Amount,COALESCE(a.NetApplied,0)+COALESCE(i.Applied,0),p.CurrencyCode,NULL,NULL,NULL,
	CASE WHEN p.Amount<>p.TotalAmount THEN N'Check recorded payment totals'
		 WHEN COALESCE(a.NetApplied,0)+COALESCE(i.Applied,0)>p.Amount THEN N'Overallocated payment'
		 WHEN COALESCE(a.NetApplied,0)+COALESCE(i.Applied,0)<p.Amount THEN N'Unapplied payment' END,0
FROM Billing.Payment p
OUTER APPLY (SELECT SUM(CASE WHEN a.StatusCode=N'Applied' THEN a.AllocationAmount WHEN a.StatusCode=N'Reversed' THEN -a.AllocationAmount END) NetApplied
	FROM Billing.AgencyBillPaymentAllocation a JOIN Billing.AgencyBillReceivable r ON r.TenantId=a.TenantId AND r.AgencyBillReceivableId=a.AgencyBillReceivableId AND r.IsDeleted=0
	WHERE a.TenantId=p.TenantId AND a.PaymentId=p.PaymentId AND a.IsDeleted=0 AND r.AccountId=p.AccountId AND r.CurrencyCode=p.CurrencyCode) a
OUTER APPLY (SELECT SUM(pa.AppliedAmount) Applied FROM Billing.PaymentApplication pa JOIN Billing.Invoice i ON i.InvoiceId=pa.InvoiceId
	WHERE pa.PaymentId=p.PaymentId AND i.TenantId=p.TenantId AND i.AccountId=p.AccountId AND i.CurrencyCode=p.CurrencyCode AND i.IsDeleted=0) i
WHERE p.IsDeleted=0
UNION ALL
SELECT i.TenantId,bp.PolicyId,bp.PolicyNumber,pa.PaymentApplicationId,N'Invoice payment application',p.StatusCode,pa.AppliedAmount,NULL,p.CurrencyCode,j.EntryNumber,j.JournalEntryId,j.ControlStatus,
	CASE WHEN i.AccountId<>p.AccountId OR i.CurrencyCode<>p.CurrencyCode THEN N'Check payment ownership or currency'
		 WHEN j.JournalEntryId IS NULL THEN N'No application journal linked' WHEN j.TotalDebit<>ABS(pa.AppliedAmount) THEN N'Check application amount' END,0
FROM Billing.PaymentApplication pa JOIN Billing.Payment p ON p.PaymentId=pa.PaymentId AND p.IsDeleted=0
JOIN Billing.Invoice i ON i.InvoiceId=pa.InvoiceId AND i.TenantId=p.TenantId AND i.IsDeleted=0
LEFT JOIN Submissions.BoundPolicy bp ON bp.PolicyId=i.PolicyId AND bp.TenantId=i.TenantId AND bp.AccountId=i.AccountId AND bp.IsDeleted=0
LEFT JOIN Finance.JournalControl j ON j.TenantId=p.TenantId AND j.SourceEventId=pa.PaymentApplicationId AND j.EntryTypeCode=N'PaymentApplication';
GO
CREATE OR ALTER TRIGGER Finance.TR_PeriodDates_GL ON Finance.AccountingPeriod AFTER INSERT,UPDATE AS
BEGIN
	SET NOCOUNT ON;
	IF EXISTS (SELECT 1 FROM inserted i LEFT JOIN deleted d ON d.AccountingPeriodId=i.AccountingPeriodId
		WHERE i.IsDeleted=0 AND (i.EndDate<i.StartDate OR ((d.AccountingPeriodId IS NULL OR d.StartDate<>i.StartDate OR d.EndDate<>i.EndDate OR d.IsDeleted=1)
			AND EXISTS(SELECT 1 FROM Finance.AccountingPeriod p WITH(UPDLOCK,HOLDLOCK) WHERE p.TenantId=i.TenantId AND p.AccountingPeriodId<>i.AccountingPeriodId AND p.IsDeleted=0 AND p.StartDate<=i.EndDate AND p.EndDate>=i.StartDate))))
		THROW 52716,'Posting periods must have valid, non-overlapping dates.',1;
	IF EXISTS (SELECT 1 FROM inserted i JOIN Finance.GeneralLedgerEntry g ON g.AccountingPeriodId=i.AccountingPeriodId
		WHERE g.TenantId<>i.TenantId OR i.IsDeleted=1 OR g.EntryDate NOT BETWEEN i.StartDate AND i.EndDate)
		THROW 52717,'Period changes cannot detach existing ledger entries.',1;
END;
