SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
BEGIN TRAN;

-- Backfill only the current stored term; do not infer historical renewals or unknown money values.
INSERT Policy.PolicyTerm
	(PolicyTermId,TenantId,PolicyId,TermNumber,EffectiveDate,ExpirationDate,TermStatusCode,TransactionTypeCode,WrittenPremium,AnnualizedPremium,Taxes,Fees,Surcharges,TotalCost,BillingTypeCode,DataCompletenessCode,RenewalRetentionCaseId,CreatedDateUtc,IsDeleted)
SELECT NEWID(),p.TenantId,p.PolicyId,1,CONVERT(date,p.EffectiveDate),CONVERT(date,p.ExpirationDate),
	   CASE WHEN p.CoverageStatus=N'Bound' THEN N'Active' ELSE p.CoverageStatus END,
	   CASE WHEN p.RenewalRetentionCaseId IS NULL THEN N'NewBusiness' ELSE N'Renewal' END,
	   p.AnnualPremium,p.AnnualPremium,NULL,NULL,NULL,NULL,NULL,N'Partial',p.RenewalRetentionCaseId,SYSUTCDATETIME(),0
FROM Submissions.BoundPolicy p WITH(UPDLOCK,HOLDLOCK)
WHERE p.IsDeleted=0 AND p.ExpirationDate>p.EffectiveDate AND NULLIF(p.CoverageStatus,N'') IS NOT NULL
  AND EXISTS(SELECT 1 FROM Core.Tenant t WHERE t.TenantId=p.TenantId AND t.IsDeleted=0)
  AND EXISTS(SELECT 1 FROM Client.Account a WHERE a.TenantId=p.TenantId AND a.AccountId=p.AccountId AND a.IsDeleted=0)
  AND NOT EXISTS(SELECT 1 FROM Policy.PolicyTerm pt WITH(UPDLOCK,HOLDLOCK) WHERE pt.TenantId=p.TenantId AND pt.PolicyId=p.PolicyId AND pt.IsDeleted=0);

INSERT Accounting.PolicyCreatedEvent
	(PolicyCreatedEventId,TenantId,PolicyId,PolicyTermId,PolicyBindTransactionId,EventTypeCode,EventVersion,CorrelationId,PayloadJson,StatusCode,AttemptCount,ErrorDetails,OccurredDateUtc,IsDeleted)
SELECT NEWID(),p.TenantId,p.PolicyId,pt.PolicyTermId,b.PolicyBindTransactionId,N'PolicyCreated',1,pt.PolicyTermId,
	   JSON_OBJECT(N'policyId':p.PolicyId,N'policyTermId':pt.PolicyTermId,N'policyBindTransactionId':b.PolicyBindTransactionId,
				   N'policyNumber':p.PolicyNumber,N'accountId':p.AccountId,N'carrierId':p.CarrierId,
				   N'annualPremium':pt.WrittenPremium,N'effectiveDate':pt.EffectiveDate,N'expirationDate':pt.ExpirationDate,
				   N'billingTypeCode':pt.BillingTypeCode,N'fees':pt.Fees,N'taxes':pt.Taxes,
				   N'seedSource':N'ExistingBoundPolicyBackfill',N'accountingConfigurationRequired':CONVERT(bit,1)),
	   N'ConfigurationRequired',0,
	   N'Existing-policy backfill is held. Verify policy term premium, fees, taxes and billing type; link one authoritative bind/review with commission details; review existing invoices and GL before release.',
	   SYSUTCDATETIME(),0
FROM Submissions.BoundPolicy p
JOIN Policy.PolicyTerm pt ON pt.TenantId=p.TenantId AND pt.PolicyId=p.PolicyId AND pt.IsDeleted=0
OUTER APPLY
(
	SELECT x.PolicyBindTransactionId FROM Submissions.PolicyBindTransaction x
	WHERE x.TenantId=p.TenantId AND x.PolicyBindTransactionId=p.PolicyBindTransactionId AND x.PolicyId=p.PolicyId AND x.IsDeleted=0
)b
WHERE p.IsDeleted=0 AND pt.EffectiveDate=CONVERT(date,p.EffectiveDate) AND pt.ExpirationDate=CONVERT(date,p.ExpirationDate)
  AND NOT EXISTS(SELECT 1 FROM Accounting.PolicyCreatedEvent e WITH(UPDLOCK,HOLDLOCK) WHERE e.TenantId=p.TenantId AND e.PolicyId=p.PolicyId AND e.PolicyTermId=pt.PolicyTermId AND e.EventTypeCode=N'PolicyCreated' AND e.EventVersion=1 AND e.IsDeleted=0)
  AND NOT EXISTS(SELECT 1 FROM Accounting.PolicyAccountingState s WHERE s.TenantId=p.TenantId AND s.PolicyId=p.PolicyId AND s.PolicyTermId=pt.PolicyTermId AND s.IsDeleted=0);
COMMIT;
GO
CREATE OR ALTER PROCEDURE Accounting.ReleaseBackfilledPolicyEvent
	@TenantId UNIQUEIDENTIFIER,@PolicyCreatedEventId UNIQUEIDENTIFIER,@UserId UNIQUEIDENTIFIER,
	@ExistingAccountingReviewed BIT
AS
BEGIN
	SET NOCOUNT ON; SET XACT_ABORT ON; SET ARITHABORT ON;
	SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN;
	IF @UserId IS NULL OR NOT EXISTS(SELECT 1 FROM IAM.[User] WHERE TenantId=@TenantId AND UserId=@UserId AND IsDeleted=0) THROW 52620,N'A tenant-scoped reviewing user is required.',1;
	IF @ExistingAccountingReviewed<>1 OR @ExistingAccountingReviewed IS NULL THROW 52621,N'Review existing invoices, receivables and GL before releasing historical accounting.',1;
	DECLARE @PolicyId UNIQUEIDENTIFIER,@TermId UNIQUEIDENTIFIER,@BindId UNIQUEIDENTIFIER,@Billing NVARCHAR(50),@Premium DECIMAL(18,2),@Fees DECIMAL(18,2),@Taxes DECIMAL(18,2),@Rate DECIMAL(9,4),@Commission DECIMAL(18,2);
	SELECT @PolicyId=PolicyId,@TermId=PolicyTermId FROM Accounting.PolicyCreatedEvent WITH(UPDLOCK,HOLDLOCK)
	WHERE TenantId=@TenantId AND PolicyCreatedEventId=@PolicyCreatedEventId AND StatusCode=N'ConfigurationRequired' AND JSON_VALUE(PayloadJson,N'$.seedSource')=N'ExistingBoundPolicyBackfill' AND IsDeleted=0;
	IF @PolicyId IS NULL THROW 52622,N'Held backfill event was not found.',1;
	SELECT @BindId=b.PolicyBindTransactionId FROM Submissions.BoundPolicy p JOIN Submissions.PolicyBindTransaction b ON b.TenantId=p.TenantId AND b.PolicyBindTransactionId=p.PolicyBindTransactionId AND b.PolicyId=p.PolicyId AND b.IsDeleted=0 WHERE p.TenantId=@TenantId AND p.PolicyId=@PolicyId AND p.IsDeleted=0
		AND EXISTS(SELECT 1 FROM Client.Account a WHERE a.TenantId=p.TenantId AND a.AccountId=p.AccountId AND a.IsDeleted=0)
		AND EXISTS(SELECT 1 FROM Agency.Carrier c WHERE c.TenantId=p.TenantId AND c.CarrierId=p.CarrierId AND c.IsDeleted=0);
	SELECT @Billing=BillingTypeCode,@Premium=WrittenPremium,@Fees=Fees,@Taxes=Taxes FROM Policy.PolicyTerm WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND PolicyTermId=@TermId AND DataCompletenessCode=N'Verified' AND ExpirationDate>EffectiveDate AND IsDeleted=0;
	IF @BindId IS NULL OR @Billing NOT IN(N'AgencyBill',N'DirectBill') OR @Billing IS NULL OR @Premium IS NULL OR @Premium<=0 OR @Fees IS NULL OR @Fees<0 OR @Taxes IS NULL OR @Taxes<0 THROW 52623,N'Configure and verify authoritative policy term amounts, billing type and bind linkage first.',1;
	IF (SELECT COUNT(*) FROM Submissions.BinderReview WHERE TenantId=@TenantId AND PolicyBindTransactionId=@BindId AND IsDeleted=0)<>1 THROW 52624,N'Exactly one authoritative binder review is required.',1;
	SELECT @Rate=COALESCE(r.CommissionPercent,b.CommissionRatePct),@Commission=b.EstimatedGrossCommission FROM Submissions.BinderReview r JOIN Submissions.PolicyBindTransaction b ON b.TenantId=r.TenantId AND b.PolicyBindTransactionId=r.PolicyBindTransactionId WHERE r.TenantId=@TenantId AND r.PolicyBindTransactionId=@BindId AND r.BillingTypeCode=@Billing AND r.Premium=@Premium AND r.Fees=@Fees AND r.Taxes=@Taxes AND r.IsDeleted=0 AND b.IsDeleted=0;
	IF @Rate IS NULL OR @Rate<0 OR @Rate>100 OR @Commission IS NULL OR @Commission<0 OR @Commission>@Premium THROW 52625,N'Configure consistent binder amounts and explicit commission rate/amount first.',1;
	IF EXISTS(SELECT 1 FROM Accounting.PolicyAccountingState WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND PolicyTermId=@TermId AND IsDeleted=0)
	   OR EXISTS(SELECT 1 FROM Billing.Invoice WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND (PolicyTermId=@TermId OR PolicyTermId IS NULL) AND IsDeleted=0)
	   OR EXISTS(SELECT 1 FROM Finance.JournalEntry WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND (PolicyTermId=@TermId OR PolicyTermId IS NULL) AND IsDeleted=0)
	   THROW 52626,N'Existing accounting must be reconciled separately; automatic backfill posting would risk duplicates.',1;
	UPDATE Accounting.PolicyCreatedEvent SET PolicyBindTransactionId=@BindId,StatusCode=N'Pending',AttemptCount=0,ErrorDetails=NULL,NextAttemptDateUtc=SYSUTCDATETIME(),ModifiedDateUtc=SYSUTCDATETIME(),
		PayloadJson=JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(PayloadJson,N'$.policyBindTransactionId',CONVERT(nvarchar(36),@BindId)),N'$.billingTypeCode',@Billing),N'$.fees',@Fees),N'$.taxes',@Taxes),N'$.commissionRatePct',@Rate),N'$.estimatedGrossCommission',@Commission),N'$.annualPremium',@Premium),N'$.accountingConfigurationRequired',CONVERT(bit,0))
	WHERE TenantId=@TenantId AND PolicyCreatedEventId=@PolicyCreatedEventId;
	INSERT Accounting.PolicyAccountingAuditEvent(PolicyAccountingAuditEventId,TenantId,PolicyId,PolicyCreatedEventId,EventTypeCode,EventDescription,DataJson,ActorUserId,CreatedDateUtc)
	VALUES(NEWID(),@TenantId,@PolicyId,@PolicyCreatedEventId,N'BackfillReleased',N'Existing-policy accounting configuration verified and event released for worker processing.',JSON_OBJECT(N'policyTermId':@TermId,N'policyBindTransactionId':@BindId,N'existingAccountingReviewed':@ExistingAccountingReviewed),@UserId,SYSUTCDATETIME());
	COMMIT;
END;
