SET NOCOUNT ON;
IF DB_NAME()<>N'AmsPoloxi_Golden' THROW 53030,'Only run on the isolated baseline.',1;
DECLARE @t uniqueidentifier='00000000-0000-0000-0000-000000000001';
IF (SELECT COUNT(*) FROM Core.Tenant)<2 OR NOT EXISTS(SELECT 1 FROM IAM.UserRole) OR NOT EXISTS(SELECT 1 FROM IAM.RolePermission)
 OR EXISTS(SELECT 1 FROM IAM.[User] WHERE IsActive<>0 OR IsLocked<>1 OR PasswordHash IS NOT NULL OR PasswordSalt IS NOT NULL OR Email NOT LIKE '%@example.invalid')
 OR EXISTS(SELECT 1 FROM IAM.UserRole m JOIN IAM.[User] u ON u.UserId=m.UserId JOIN IAM.Role r ON r.RoleId=m.RoleId WHERE m.TenantId<>u.TenantId OR r.TenantId<>u.TenantId)
 THROW 53031,'Identity or tenant isolation check failed.',1;
IF EXISTS(SELECT 1 FROM sys.foreign_keys WHERE is_disabled=1 OR is_not_trusted=1) THROW 53032,'Disabled or untrusted foreign keys.',1;
IF EXISTS(SELECT 1 FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.partitions p ON p.object_id=t.object_id AND p.index_id IN(0,1)
 WHERE p.rows>0 AND s.name+'.'+t.name NOT IN (
 'Master.Currency','Master.Country','Master.TimeZone','Master.StatusCategory','Master.StatusCode','Master.PermissionAction','Master.CommissionPayeeType','Master.CommissionBasisType','Master.Industry','Master.PaymentTerm',
 'Core.Tenant','Core.Company','Core.Branch','Core.Carrier','IAM.Role','IAM.Permission','IAM.RolePermission','IAM.User','IAM.UserRole','Agency.Carrier','Agency.LineOfBusiness','CRM.OpportunityStage',
 'Finance.ChartOfAccount','Finance.GLAccount','Accounting.PolicyAccountingOption','Billing.AgencyBillOption','Commission.CommissionAccountingOption','Commission.CommissionPlan','Commission.CommissionPayee','Commission.CommissionSplitRule','Submissions.SubmissionReferenceOption','Policy.PolicyLifecycleOption','Submissions.PolicyBindStatus','Submissions.PolicyCreationSource',
 'CRM.Lead','Client.Account','CRM.Opportunity','CRM.OpportunityLine','Submissions.Submission','Submissions.SubmissionLine','Submissions.SubmissionMarket','Submissions.SubmissionMarketLine','Submissions.QuoteRequest','Submissions.Quote','Submissions.QuoteLine','Submissions.Proposal','Submissions.ProposalQuote','Submissions.CustomerAuthorization','Submissions.PolicyBindTransaction','Submissions.BindStatusHistory','Submissions.PolicyBindCommissionAllocationSnapshot','Submissions.BinderReview','Submissions.BoundPolicy',
 'Policy.PolicyAssignment','Policy.PolicyNamedInsured','Policy.PolicyTerm','Policy.PolicyCoverageSummary','Policy.PolicyTransaction','Policy.PolicyVersion','Commission.CommissionTransaction','Accounting.PolicyCreatedEvent','Accounting.PolicyAccountingState','Accounting.PolicyAccountingAuditEvent','Accounting.PolicyAccountingWorkItem','Accounting.PolicyCommissionSplit','Accounting.CarrierPayable','Commission.CommissionExpectedReceivable','Billing.Invoice','Billing.InvoiceLine','Billing.AgencyBillReceivable','Billing.AgencyBillInstallment','Finance.AccountingPeriod','Finance.JournalEntry','Finance.JournalEntryLine','Finance.GeneralLedgerEntry','Finance.TrialBalanceSnapshot'))
 THROW 53033,'Unexpected populated table. Inspect Inventory.sql.',1;
IF (SELECT COUNT(*) FROM Submissions.BoundPolicy)<>2 OR (SELECT COUNT(*) FROM Policy.PolicyTerm)<>2 OR (SELECT COUNT(*) FROM Client.Account)<>2 OR (SELECT COUNT(*) FROM CRM.Lead)<>2 OR (SELECT COUNT(*) FROM Submissions.Quote)<>2 OR (SELECT COUNT(*) FROM Accounting.PolicyCreatedEvent)<>2 OR (SELECT COUNT(*) FROM Accounting.PolicyAccountingState)<>2 THROW 53034,'Unexpected lifecycle count.',1;
IF (SELECT COUNT(DISTINCT b.PolicyId) FROM Submissions.BoundPolicy b
 JOIN Client.Account a ON a.TenantId=b.TenantId AND a.AccountId=b.AccountId
 JOIN CRM.Lead l ON l.TenantId=b.TenantId AND l.AccountId=a.AccountId
 JOIN CRM.Opportunity o ON o.TenantId=b.TenantId AND o.AccountId=a.AccountId AND o.LeadId=l.LeadId
 JOIN Submissions.Submission s ON s.TenantId=b.TenantId AND s.AccountId=a.AccountId AND s.OpportunityId=o.OpportunityId AND s.SubmissionId=b.SubmissionId
 JOIN Submissions.SubmissionMarket m ON m.TenantId=b.TenantId AND m.SubmissionId=s.SubmissionId AND m.CarrierId=b.CarrierId
 JOIN Submissions.QuoteRequest r ON r.TenantId=b.TenantId AND r.SubmissionId=s.SubmissionId AND r.SubmissionMarketId=m.SubmissionMarketId AND r.CarrierId=b.CarrierId
 JOIN Submissions.Quote q ON q.SubmissionId=s.SubmissionId AND q.QuoteRequestId=r.QuoteRequestId AND q.QuoteId=b.QuoteId AND q.CarrierId=b.CarrierId AND q.Status='Bound'
 JOIN Submissions.PolicyBindTransaction x ON x.TenantId=b.TenantId AND x.PolicyBindTransactionId=b.PolicyBindTransactionId AND x.PolicyId=b.PolicyId AND x.QuoteId=q.QuoteId AND x.BindStatusCode='Bound' AND x.BoundDateUtc IS NOT NULL
 JOIN Submissions.ProposalQuote pq ON pq.TenantId=b.TenantId AND pq.ProposalId=x.ProposalId AND pq.QuoteId=q.QuoteId AND pq.SubmissionId=s.SubmissionId
 JOIN Submissions.Proposal pr ON pr.ProposalId=pq.ProposalId AND pr.TenantId=b.TenantId AND pr.SubmissionId=s.SubmissionId
 JOIN Submissions.CustomerAuthorization ca ON ca.TenantId=b.TenantId AND ca.CustomerAuthorizationId=x.CustomerAuthorizationId AND ca.QuoteId=q.QuoteId AND ca.ProposalId=pr.ProposalId AND ca.PolicyBindTransactionId=x.PolicyBindTransactionId
 JOIN Policy.PolicyTerm pt ON pt.TenantId=b.TenantId AND pt.PolicyId=b.PolicyId AND pt.WrittenPremium=q.AnnualPremium AND pt.WrittenPremium=x.FinalPremium AND pt.WrittenPremium=b.AnnualPremium
 JOIN Policy.PolicyVersion v ON v.TenantId=b.TenantId AND v.PolicyId=b.PolicyId AND v.PolicyTermId=pt.PolicyTermId AND v.PolicyVersionId=b.CurrentPolicyVersionId
 JOIN Policy.PolicyTransaction tx ON tx.TenantId=b.TenantId AND tx.PolicyTransactionId=v.PolicyTransactionId AND tx.PolicyTermId=pt.PolicyTermId AND tx.NewWrittenPremium=pt.WrittenPremium
 JOIN Accounting.PolicyCreatedEvent e ON e.TenantId=b.TenantId AND e.PolicyId=b.PolicyId AND e.PolicyTermId=pt.PolicyTermId AND e.PolicyBindTransactionId=x.PolicyBindTransactionId AND e.StatusCode='Completed'
 JOIN Accounting.PolicyAccountingState st ON st.TenantId=b.TenantId AND st.PolicyId=b.PolicyId AND st.PolicyTermId=pt.PolicyTermId AND st.PolicyCreatedEventId=e.PolicyCreatedEventId AND st.PremiumAmount=pt.WrittenPremium AND st.BillingTypeCode=pt.BillingTypeCode AND st.StatusCode='Synchronized'
 JOIN Finance.JournalControl j ON j.TenantId=b.TenantId AND j.SourceEventId=e.PolicyCreatedEventId AND j.JournalEntryId=st.JournalEntryId AND j.ControlStatus='GL verified' AND j.TotalDebit=IIF(st.BillingTypeCode='AgencyBill',st.InvoiceAmount,st.CommissionAmount)
 JOIN Commission.CommissionExpectedReceivable cr ON cr.TenantId=b.TenantId AND cr.PolicyId=b.PolicyId AND cr.CommissionExpectedReceivableId=st.CommissionExpectedReceivableId AND cr.ExpectedCommissionAmount=st.CommissionAmount
 JOIN Commission.CommissionTransaction ct ON ct.TenantId=b.TenantId AND ct.SourceEntityId=b.PolicyId AND ct.CommissionAmount=st.CommissionAmount AND ct.PayoutId IS NULL
 JOIN Accounting.PolicyCommissionSplit sp ON sp.TenantId=b.TenantId AND sp.PolicyCreatedEventId=e.PolicyCreatedEventId AND sp.CommissionTransactionId=ct.TransactionId AND sp.SplitAmount=st.CommissionAmount
 WHERE b.TenantId=@t AND b.IsDeleted=0 AND b.Status='Active' AND b.PolicyNumber IN ('GOLDEN-001','GOLDEN-002'))<>2 THROW 53035,'Incomplete policy, commission or GL linkage.',1;
IF (SELECT COUNT(*) FROM Billing.Invoice)<>1 OR (SELECT COUNT(*) FROM Accounting.CarrierPayable)<>1 OR (SELECT COUNT(*) FROM Billing.AgencyBillReceivable)<>1
 OR NOT EXISTS(SELECT 1 FROM Accounting.PolicyAccountingState s JOIN Billing.Invoice i ON i.TenantId=s.TenantId AND i.InvoiceId=s.InvoiceId AND i.PolicyId=s.PolicyId AND i.TotalAmount=s.InvoiceAmount
 JOIN Billing.AgencyBillReceivable r ON r.TenantId=s.TenantId AND r.SourceInvoiceId=i.InvoiceId AND r.AgencyBillReceivableId=s.AgencyBillReceivableId AND r.OriginalAmount=i.TotalAmount
 JOIN Accounting.CarrierPayable p ON p.TenantId=s.TenantId AND p.CarrierPayableId=s.CarrierPayableId AND p.PayableAmount=s.PremiumAmount-s.CommissionAmount AND p.PaidAmount=0
 WHERE s.TenantId=@t AND s.BillingTypeCode='AgencyBill' AND s.InvoiceAmount>0 AND EXISTS(SELECT 1 FROM Billing.AgencyBillInstallment k WHERE k.TenantId=@t AND k.AgencyBillReceivableId=r.AgencyBillReceivableId HAVING COUNT(*)=s.InstallmentCount AND SUM(k.InstallmentAmount)=i.TotalAmount))
 OR NOT EXISTS(SELECT 1 FROM Accounting.PolicyAccountingState WHERE TenantId=@t AND BillingTypeCode='DirectBill' AND InvoiceId IS NULL AND AgencyBillReceivableId IS NULL AND CarrierPayableId IS NULL AND OutstandingBalance=0)
 THROW 53036,'Billing separation or installment reconciliation failed.',1;
IF (SELECT COUNT(*) FROM Finance.JournalEntry)<>2 OR (SELECT COUNT(*) FROM Commission.CommissionTransaction)<>2 OR (SELECT COUNT(*) FROM Accounting.PolicyCommissionSplit)<>2
 OR (SELECT COUNT(*) FROM Commission.CommissionExpectedReceivable)<>2 OR (SELECT COUNT(*) FROM Finance.GeneralLedgerEntry)<>(SELECT COUNT(*) FROM Finance.JournalEntryLine)
 OR NOT EXISTS(SELECT 1 FROM Finance.GeneralLedgerEntry WHERE TenantId=@t HAVING SUM(DebitAmount)=SUM(CreditAmount) AND SUM(DebitAmount)>0)
 OR NOT EXISTS(SELECT 1 FROM Finance.TrialBalanceSnapshot WHERE TenantId=@t HAVING SUM(NetBalance)=0 AND SUM(DebitBalance)=SUM(CreditBalance) AND SUM(DebitBalance)>0)
 THROW 53037,'Duplicate postings or unbalanced trial balance.',1;
SELECT s.BillingTypeCode,s.PremiumAmount,s.InvoiceAmount,s.CarrierPayableAmount,s.CommissionAmount,j.ControlStatus FROM Accounting.PolicyAccountingState s JOIN Finance.JournalControl j ON j.TenantId=s.TenantId AND j.JournalEntryId=s.JournalEntryId;
