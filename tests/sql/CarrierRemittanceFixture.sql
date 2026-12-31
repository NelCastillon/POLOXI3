-- Setup only. Run with the repository remittance SQL on the same outer rollback transaction.
SET XACT_ABORT ON;
IF @@TRANCOUNT<>1 THROW 52880,'Rollback transaction required.',1;
DECLARE @tenant uniqueidentifier,@actor uniqueidentifier,@policy uniqueidentifier,@term uniqueidentifier,@event uniqueidentifier,@account uniqueidentifier,@carrier uniqueidentifier,@premium decimal(18,2),@currency nvarchar(3),@status int,@trust nvarchar(50),@invoice uniqueidentifier=NEWID(),@ar uniqueidentifier=NEWID(),@cp uniqueidentifier=NEWID(),@day date=CONVERT(date,SYSUTCDATETIME());
SELECT TOP(1) @tenant=e.TenantId,@actor=u.UserId,@policy=e.PolicyId,@term=e.PolicyTermId,@event=e.PolicyCreatedEventId,@account=p.AccountId,@carrier=p.CarrierId,@premium=t.WrittenPremium,@currency=i.CurrencyCode,@status=i.InvoiceStatusCodeId,@trust=o.OptionCode
FROM Accounting.PolicyCreatedEvent e JOIN Policy.PolicyTerm t ON t.TenantId=e.TenantId AND t.PolicyTermId=e.PolicyTermId AND t.PolicyId=e.PolicyId
JOIN Submissions.BoundPolicy p ON p.TenantId=e.TenantId AND p.PolicyId=e.PolicyId
JOIN IAM.[User] u ON u.TenantId=e.TenantId AND u.IsActive=1 AND u.IsDeleted=0
JOIN Billing.Invoice i ON i.TenantId=e.TenantId AND i.IsDeleted=0
JOIN Billing.AgencyBillOption o ON o.TenantId=e.TenantId AND o.OptionGroupCode=N'TrustAccount' AND o.IsDefault=1 AND o.IsActive=1 AND o.IsDeleted=0
WHERE e.IsDeleted=0 AND p.IsDeleted=0 AND t.WrittenPremium>0 AND p.CarrierId IS NOT NULL AND p.AccountId IS NOT NULL
AND EXISTS(SELECT 1 FROM Finance.AccountingPeriod a WHERE a.TenantId=e.TenantId AND @day BETWEEN a.StartDate AND a.EndDate AND a.StatusCode=N'Open' AND a.IsDeleted=0)
AND NOT EXISTS(SELECT 1 FROM Accounting.PolicyAccountingState s WHERE s.TenantId=e.TenantId AND s.PolicyId=e.PolicyId)
AND NOT EXISTS(SELECT 1 FROM Billing.Invoice v WHERE v.TenantId=e.TenantId AND v.SourceEventId=e.PolicyCreatedEventId)
ORDER BY e.PolicyCreatedEventId,u.UserId,i.InvoiceId;
IF @tenant IS NULL THROW 52881,'No eligible test event.',1;
INSERT Billing.Invoice(InvoiceId,TenantId,AccountId,InvoiceNumber,InvoiceDate,DueDate,InvoiceStatusCodeId,CurrencyCode,TotalAmount,BalanceAmount,BillingTypeCode,StatusCode,PolicyId,PolicyTermId,SourceEventId)
VALUES(@invoice,@tenant,@account,CONVERT(nvarchar(36),@invoice),@day,@day,@status,@currency,@premium,0,N'AgencyBill',N'Paid',@policy,@term,@event);
INSERT Billing.AgencyBillReceivable(AgencyBillReceivableId,TenantId,ReceivableNumber,SourceTypeCode,SourceInvoiceId,PolicyId,PolicyTermId,AccountId,CarrierId,CurrencyCode,TransactionDate,DueDate,OriginalAmount,AllocatedAmount,SourceEventId)
VALUES(@ar,@tenant,CONVERT(nvarchar(36),@ar),N'PolicyCreated',@invoice,@policy,@term,@account,@carrier,@currency,@day,@day,@premium,@premium,@event);
INSERT Accounting.CarrierPayable(CarrierPayableId,TenantId,PolicyId,PolicyTermId,PolicyCreatedEventId,CarrierId,PayableNumber,PremiumAmount,CommissionAmount,PayableAmount,DueDate,CurrencyCode,TrustRequired,StatusCode)
VALUES(@cp,@tenant,@policy,@term,@event,@carrier,CONVERT(nvarchar(36),@cp),@premium,0,@premium,@day,@currency,1,N'PendingRemittance');
INSERT Accounting.PolicyAccountingState(TenantId,PolicyId,PolicyTermId,PolicyCreatedEventId,BillingTypeCode,PremiumAmount,CurrencyCode,CarrierPayableId,AgencyBillReceivableId,InvoiceId,StatusCode)
VALUES(@tenant,@policy,@term,@event,N'AgencyBill',@premium,@currency,@cp,@ar,@invoice,N'Synchronized');
INSERT Billing.PremiumTrustTransaction(TenantId,TrustAccountCode,TransactionTypeCode,AgencyBillReceivableId,TransactionDate,Amount,DirectionCode,StatusCode)
VALUES(@tenant,@trust,N'PremiumReceipt',@ar,@day,@premium,N'Credit',N'Posted');
SELECT @tenant TenantId,@actor UserId,@cp CarrierPayableId,@premium Amount,@day RemittanceDate,CONVERT(nvarchar(36),@cp) ReferenceNumber,@ar ReceivableId INTO #remit;
