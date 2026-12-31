SET NOCOUNT ON;
IF DB_NAME()<>N'AmsPoloxi_Golden_Work' THROW 53110,'Working database only.',1;
IF EXISTS(SELECT 1 FROM dbo._Migrations) OR EXISTS(SELECT 1 FROM sys.foreign_keys WHERE is_disabled=1 OR is_not_trusted=1)
 THROW 53111,'Review migration or constraint drift.',1;
IF EXISTS(SELECT 1 FROM IAM.[User] WHERE Email LIKE '%@example.invalid' AND (IsActive=1 OR IsLocked=0 OR IsLockedOut=0 OR PasswordHash IS NOT NULL OR PasswordSalt IS NOT NULL))
 THROW 53112,'Masked identity no longer quarantined.',1;
IF EXISTS(SELECT TenantId,PolicyId,PolicyNumber FROM AmsPoloxi_Golden.Submissions.BoundPolicy EXCEPT SELECT TenantId,PolicyId,PolicyNumber FROM Submissions.BoundPolicy)
 THROW 53113,'Missing Golden policy identity.',1;
IF EXISTS(SELECT 1 FROM Finance.JournalControl WHERE ControlStatus IS NULL OR ControlStatus<>'GL verified')
 THROW 53114,'Unverified journal; review before acceptance.',1;
SELECT TenantId,COUNT(*) LedgerLines,SUM(DebitAmount) Debits,SUM(CreditAmount) Credits FROM Finance.GeneralLedgerEntry GROUP BY TenantId;
IF NOT EXISTS(SELECT 1 FROM Finance.GeneralLedgerEntry) OR EXISTS(SELECT TenantId FROM Finance.GeneralLedgerEntry GROUP BY TenantId HAVING SUM(DebitAmount)<>SUM(CreditAmount))
 THROW 53115,'Missing or unbalanced ledger.',1;
SELECT b.PolicyNumber,s.BillingTypeCode,s.InvoiceAmount,p.PayableAmount,p.PaidAmount,p.RemittedDateUtc,
 c.ExpectedCommissionAmount,c.ReceivedCommissionAmount,c.ReconciledCommissionAmount
FROM Submissions.BoundPolicy b JOIN Accounting.PolicyAccountingState s ON s.TenantId=b.TenantId AND s.PolicyId=b.PolicyId AND s.IsDeleted=0
LEFT JOIN Accounting.CarrierPayable p ON p.TenantId=s.TenantId AND p.PolicyId=s.PolicyId AND p.PolicyCreatedEventId=s.PolicyCreatedEventId AND p.IsDeleted=0
LEFT JOIN Commission.CommissionExpectedReceivable c ON c.TenantId=s.TenantId AND c.PolicyId=s.PolicyId AND c.CommissionExpectedReceivableId=s.CommissionExpectedReceivableId AND c.IsDeleted=0;
SELECT (SELECT COUNT(*) FROM Billing.Payment) Payments,(SELECT COUNT(*) FROM Billing.PaymentApplication) Applications,
 (SELECT COUNT(*) FROM Billing.AgencyBillPaymentAllocation) Allocations,(SELECT COUNT(*) FROM Billing.PremiumTrustTransaction) TrustEntries,
 (SELECT COUNT(*) FROM Commission.CommissionPayout) Payouts,(SELECT COUNT(*) FROM Policy.PolicyEndorsement) Endorsements,
 (SELECT COUNT(*) FROM Policy.PolicyCancellation) Cancellations,(SELECT COUNT(*) FROM Renewal.RetentionCase) RenewalCases,
 (SELECT COUNT(*) FROM Policy.PolicyTerm WHERE TransactionTypeCode='Renewal') RenewalTerms,
 (SELECT COUNT(*) FROM IAM.[User] WHERE IsActive=1 AND IsDeleted=0 AND IsLocked=0 AND IsLockedOut=0 AND Email NOT LIKE '%@example.invalid') NamedUsers;
