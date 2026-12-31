SET NOCOUNT ON;
IF DB_NAME()<>'AmsPoloxi_Golden_Work' THROW 53410,'Acceptance working database only.',1;
DECLARE @tenant uniqueidentifier=(SELECT TenantId FROM Submissions.BoundPolicy WHERE PolicyNumber='GOLDEN-001' AND IsDeleted=0);
IF @tenant IS NULL OR NOT EXISTS(SELECT 1 FROM Submissions.BoundPolicy WHERE TenantId=@tenant AND PolicyNumber='GOLDEN-002' AND IsDeleted=0)
 THROW 53411,'Both acceptance policies are required in the same tenant.',1;
DECLARE @checks TABLE (Evidence nvarchar(100), Present bit);
INSERT @checks VALUES
('Named MFA user with accepted invitation and current role',IIF(EXISTS(
 SELECT 1 FROM IAM.[User] u JOIN IAM.UserRole ur ON ur.TenantId=u.TenantId AND ur.UserId=u.UserId
 JOIN IAM.Role r ON r.TenantId=u.TenantId AND r.RoleId=ur.RoleId AND r.IsActive=1 AND r.IsDeleted=0
 WHERE u.TenantId=@tenant AND u.Email NOT LIKE '%@example.invalid' AND u.MfaEnabled=1 AND u.IsActive=1 AND u.IsDeleted=0 AND u.IsLocked=0 AND u.IsLockedOut=0
 AND ur.IsActive=1 AND ur.IsDeleted=0 AND ur.EffectiveStartDateUtc<=SYSUTCDATETIME() AND (ur.EffectiveEndDateUtc IS NULL OR ur.EffectiveEndDateUtc>SYSUTCDATETIME())
 AND (EXISTS(SELECT 1 FROM IAM.UserInvitation i WHERE i.TenantId=u.TenantId AND i.AcceptedUserId=u.UserId AND i.RoleId=r.RoleId AND i.IsDeleted=0 AND i.RevokedDateUtc IS NULL AND i.AcceptedDateUtc IS NOT NULL)
 OR EXISTS(SELECT 1 FROM Core.TenantAdministratorInvitation i WHERE i.TenantId=u.TenantId AND i.AcceptedUserId=u.UserId AND i.IsDeleted=0 AND i.RevokedDateUtc IS NULL AND i.AcceptedDateUtc IS NOT NULL AND r.RoleCode='TENANT_ADMIN'))),1,0)),
('Agency receipt with payment, trust credit and verified journal',IIF(EXISTS(
 SELECT 1 FROM Accounting.PolicyAccountingState s JOIN Submissions.BoundPolicy b ON b.TenantId=s.TenantId AND b.PolicyId=s.PolicyId AND b.PolicyNumber='GOLDEN-001'
 JOIN Billing.AgencyBillPaymentAllocation a ON a.TenantId=s.TenantId AND a.AgencyBillReceivableId=s.AgencyBillReceivableId AND a.IsDeleted=0 AND a.StatusCode='Applied'
 JOIN Billing.Payment p ON p.TenantId=a.TenantId AND p.PaymentId=a.PaymentId AND p.AccountId=b.AccountId AND p.IsDeleted=0 AND p.CurrencyCode=s.CurrencyCode
 JOIN Billing.PremiumTrustTransaction t ON t.TenantId=a.TenantId AND t.PaymentId=p.PaymentId AND t.PaymentAllocationId=a.AgencyBillPaymentAllocationId AND t.AgencyBillReceivableId=s.AgencyBillReceivableId AND t.Amount=a.AllocationAmount AND t.DirectionCode='Credit' AND t.IsDeleted=0
 JOIN Finance.JournalControl j ON j.TenantId=a.TenantId AND j.SourceEventId=a.AgencyBillPaymentAllocationId AND j.EntryTypeCode='PaymentAllocation' AND j.ControlStatus='GL verified' AND j.TotalDebit=a.AllocationAmount
 WHERE s.TenantId=@tenant AND s.IsDeleted=0 AND a.AllocationAmount>0 AND NOT EXISTS(SELECT 1 FROM Billing.AgencyBillPaymentAllocation x WHERE x.TenantId=a.TenantId AND x.ReversalOfAllocationId=a.AgencyBillPaymentAllocationId AND x.IsDeleted=0)),1,0)),
('Carrier payable fully remitted with verified journal',IIF(EXISTS(
 SELECT 1 FROM Accounting.CarrierPayable p JOIN Submissions.BoundPolicy b ON b.TenantId=p.TenantId AND b.PolicyId=p.PolicyId AND b.PolicyNumber='GOLDEN-001'
 JOIN Accounting.PolicyAccountingState s ON s.TenantId=p.TenantId AND s.PolicyId=p.PolicyId AND s.CarrierPayableId=p.CarrierPayableId AND s.PolicyTermId=p.PolicyTermId AND s.IsDeleted=0
 JOIN Finance.JournalControl j ON j.TenantId=p.TenantId AND j.SourceEventId=p.CarrierPayableId AND j.EntryTypeCode='CarrierRemittance' AND j.ControlStatus='GL verified' AND j.TotalDebit=p.PaidAmount
 WHERE p.TenantId=@tenant AND p.PaidAmount=p.PayableAmount AND p.PaidAmount>0 AND p.RemittedDateUtc IS NOT NULL AND p.IsDeleted=0),1,0)),
('Direct commission reconciled and payout posted',IIF(EXISTS(
 SELECT 1 FROM Submissions.BoundPolicy b JOIN Commission.CommissionExpectedReceivable c ON c.TenantId=b.TenantId AND c.PolicyId=b.PolicyId AND c.IsDeleted=0
 JOIN Accounting.PolicyCommissionSplit sp ON sp.TenantId=c.TenantId AND sp.PolicyCreatedEventId=c.PolicyCreatedEventId AND sp.IsDeleted=0
 JOIN Commission.CommissionTransaction ct ON ct.TenantId=c.TenantId AND ct.SourceEntityId=b.PolicyId AND ct.TransactionId=sp.CommissionTransactionId AND ct.IsDeleted=0
 JOIN Commission.CommissionPayout p ON p.TenantId=ct.TenantId AND p.PayoutId=ct.PayoutId AND p.ProcessedDateUtc IS NOT NULL AND p.IsDeleted=0
 JOIN Finance.JournalControl j ON j.TenantId=p.TenantId AND j.SourceEventId=p.PayoutId AND j.EntryTypeCode='CommissionPayout' AND j.ControlStatus='GL verified' AND j.TotalDebit=p.TotalAmount
 WHERE b.TenantId=@tenant AND b.PolicyNumber='GOLDEN-002' AND c.ExpectedCommissionAmount>0 AND c.ReceivedCommissionAmount=c.ExpectedCommissionAmount AND c.ReconciledCommissionAmount=c.ExpectedCommissionAmount),1,0)),
('Endorsement linked to posted accounting',IIF(EXISTS(
 SELECT 1 FROM Accounting.EndorsementPosting a JOIN Policy.PolicyEndorsement e ON e.TenantId=a.TenantId AND e.EndorsementId=a.EndorsementId AND e.PolicyId=a.PolicyId AND e.IsDeleted=0
 JOIN Submissions.BoundPolicy b ON b.TenantId=a.TenantId AND b.PolicyId=a.PolicyId AND b.PolicyNumber IN ('GOLDEN-001','GOLDEN-002')
 JOIN Finance.JournalControl j ON j.TenantId=a.TenantId AND j.JournalEntryId=a.JournalEntryId AND j.ControlStatus='GL verified' WHERE a.TenantId=@tenant AND a.IsDeleted=0),1,0)),
('Cancellation linked to completed transaction',IIF(EXISTS(
 SELECT 1 FROM Policy.PolicyCancellation c JOIN Policy.PolicyTransaction t ON t.TenantId=c.TenantId AND t.PolicyId=c.PolicyId AND t.PolicyTransactionId=c.PolicyTransactionId
 JOIN Submissions.BoundPolicy b ON b.TenantId=c.TenantId AND b.PolicyId=c.PolicyId AND b.PolicyNumber IN ('GOLDEN-001','GOLDEN-002')
 WHERE c.TenantId=@tenant AND c.IsDeleted=0 AND t.IsDeleted=0 AND t.TransactionTypeCode='Cancellation' AND t.TransactionStatusCode='Completed' AND c.CancellationDate IS NOT NULL),1,0)),
('Completed renewal with source and result terms',IIF(EXISTS(
 SELECT 1 FROM Renewal.RetentionCase r JOIN Policy.PolicyTerm s ON s.TenantId=r.TenantId AND s.PolicyTermId=r.SourcePolicyTermId AND s.PolicyId=r.PolicyId AND s.IsDeleted=0
 JOIN Submissions.BoundPolicy b ON b.TenantId=r.TenantId AND b.PolicyId=r.PolicyId AND b.PolicyNumber IN ('GOLDEN-001','GOLDEN-002')
 JOIN Policy.PolicyTerm t ON t.TenantId=r.TenantId AND t.PolicyTermId=r.ResultPolicyTermId AND t.PolicyId=r.ResultPolicyId AND t.IsDeleted=0 AND t.PolicyTermId<>s.PolicyTermId
 WHERE r.TenantId=@tenant AND r.IsDeleted=0 AND r.CompletedDateUtc IS NOT NULL AND t.TransactionTypeCode='Renewal'),1,0));
SELECT Evidence,Present FROM @checks ORDER BY Evidence;
IF EXISTS(SELECT 1 FROM @checks WHERE Present=0) THROW 53412,'Acceptance evidence incomplete. Do not release.',1;
