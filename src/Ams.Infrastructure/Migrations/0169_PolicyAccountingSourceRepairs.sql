SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
BEGIN TRAN;
DECLARE @Carriers TABLE(TenantId UNIQUEIDENTIFIER,CarrierId UNIQUEIDENTIFIER);
-- Preserve the exact tenant and carrier identity; no name matching or replacement IDs.
INSERT Agency.Carrier(CarrierId,TenantId,CarrierName,IsActive,CreatedDateUtc,IsDeleted)
OUTPUT inserted.TenantId,inserted.CarrierId INTO @Carriers
SELECT c.CarrierId,c.TenantId,c.CarrierName,c.IsActive,c.CreatedDateUtc,0
FROM Core.Carrier c
WHERE c.IsDeleted=0 AND NULLIF(LTRIM(RTRIM(c.CarrierName)),N'') IS NOT NULL
  AND EXISTS(SELECT 1 FROM Submissions.BoundPolicy p WHERE p.TenantId=c.TenantId AND p.CarrierId=c.CarrierId AND p.IsDeleted=0)
  AND NOT EXISTS(SELECT 1 FROM Agency.Carrier a WITH(UPDLOCK,HOLDLOCK) WHERE a.CarrierId=c.CarrierId);
INSERT Policy.PolicyAuditEvent(PolicyAuditEventId,TenantId,EntityType,EntityId,PolicyId,ActionCode,SourceCode,AfterJson,CreatedDateUtc,IsDeleted)
SELECT NEWID(),p.TenantId,N'Policy',p.PolicyId,p.PolicyId,N'CarrierReferenceSynchronized',N'LinkedDatabaseRepair',
	   JSON_OBJECT(N'carrierId':p.CarrierId,N'sourceTable':N'Core.Carrier',N'carrierName':c.CarrierName),SYSUTCDATETIME(),0
FROM Submissions.BoundPolicy p JOIN @Carriers r ON r.TenantId=p.TenantId AND r.CarrierId=p.CarrierId
JOIN Core.Carrier c ON c.TenantId=r.TenantId AND c.CarrierId=r.CarrierId WHERE p.IsDeleted=0;

DECLARE @Premiums TABLE(TenantId UNIQUEIDENTIFIER,PolicyId UNIQUEIDENTIFIER,Premium DECIMAL(18,2));
;WITH evidence AS
(
	SELECT p.TenantId,p.PolicyId,b.FinalPremium Premium FROM Submissions.BoundPolicy p JOIN Submissions.PolicyBindTransaction b ON b.TenantId=p.TenantId AND b.PolicyBindTransactionId=p.PolicyBindTransactionId AND b.PolicyId=p.PolicyId AND b.IsDeleted=0 WHERE p.AnnualPremium=0 AND p.IsDeleted=0 AND b.FinalPremium>0
	UNION ALL
	SELECT p.TenantId,p.PolicyId,b.AnnualPremium FROM Submissions.BoundPolicy p JOIN Submissions.PolicyBindTransaction b ON b.TenantId=p.TenantId AND b.PolicyBindTransactionId=p.PolicyBindTransactionId AND b.PolicyId=p.PolicyId AND b.IsDeleted=0 WHERE p.AnnualPremium=0 AND p.IsDeleted=0 AND b.AnnualPremium>0
	UNION ALL
	SELECT p.TenantId,p.PolicyId,q.AnnualPremium FROM Submissions.BoundPolicy p JOIN Submissions.Submission s ON s.TenantId=p.TenantId AND s.SubmissionId=p.SubmissionId AND s.IsDeleted=0 JOIN Submissions.Quote q ON q.SubmissionId=s.SubmissionId AND q.QuoteId=p.QuoteId AND q.CarrierId=p.CarrierId AND q.IsDeleted=0 WHERE p.AnnualPremium=0 AND p.IsDeleted=0 AND q.AnnualPremium>0
)
INSERT @Premiums SELECT TenantId,PolicyId,MIN(Premium) FROM evidence GROUP BY TenantId,PolicyId HAVING COUNT(DISTINCT Premium)=1;
DECLARE @Changed TABLE(TenantId UNIQUEIDENTIFIER,PolicyId UNIQUEIDENTIFIER,OldPremium DECIMAL(18,2),NewPremium DECIMAL(18,2));
UPDATE p SET AnnualPremium=r.Premium,ModifiedDateUtc=SYSUTCDATETIME()
OUTPUT inserted.TenantId,inserted.PolicyId,deleted.AnnualPremium,inserted.AnnualPremium INTO @Changed
FROM Submissions.BoundPolicy p JOIN @Premiums r ON r.TenantId=p.TenantId AND r.PolicyId=p.PolicyId
WHERE p.AnnualPremium=0 AND p.IsDeleted=0
  AND NOT EXISTS(SELECT 1 FROM Accounting.PolicyAccountingState s WHERE s.TenantId=p.TenantId AND s.PolicyId=p.PolicyId AND s.IsDeleted=0)
  AND NOT EXISTS(SELECT 1 FROM Billing.Invoice i WHERE i.TenantId=p.TenantId AND i.PolicyId=p.PolicyId AND i.IsDeleted=0)
  AND NOT EXISTS(SELECT 1 FROM Finance.JournalEntry j WHERE j.TenantId=p.TenantId AND j.PolicyId=p.PolicyId AND j.IsDeleted=0);
UPDATE pt SET WrittenPremium=r.NewPremium,AnnualizedPremium=r.NewPremium,
	TotalCost=CASE WHEN pt.Fees IS NOT NULL AND pt.Taxes IS NOT NULL AND pt.Surcharges IS NOT NULL THEN r.NewPremium+pt.Fees+pt.Taxes+pt.Surcharges ELSE NULL END,ModifiedDateUtc=SYSUTCDATETIME()
FROM Policy.PolicyTerm pt JOIN @Changed r ON r.TenantId=pt.TenantId AND r.PolicyId=pt.PolicyId
JOIN Submissions.BoundPolicy p ON p.TenantId=pt.TenantId AND p.PolicyId=pt.PolicyId
WHERE pt.IsDeleted=0 AND pt.DataCompletenessCode=N'Partial' AND pt.WrittenPremium=r.OldPremium
  AND pt.EffectiveDate=CONVERT(date,p.EffectiveDate) AND pt.ExpirationDate=CONVERT(date,p.ExpirationDate)
  AND EXISTS(SELECT 1 FROM Accounting.PolicyCreatedEvent e WHERE e.TenantId=pt.TenantId AND e.PolicyId=pt.PolicyId AND e.PolicyTermId=pt.PolicyTermId AND e.StatusCode=N'ConfigurationRequired' AND JSON_VALUE(e.PayloadJson,N'$.seedSource')=N'ExistingBoundPolicyBackfill' AND e.IsDeleted=0);
INSERT Policy.PolicyAuditEvent(PolicyAuditEventId,TenantId,EntityType,EntityId,PolicyId,ActionCode,SourceCode,BeforeJson,AfterJson,CreatedDateUtc,IsDeleted)
SELECT NEWID(),TenantId,N'Policy',PolicyId,PolicyId,N'PremiumSynchronized',N'LinkedDatabaseRepair',JSON_OBJECT(N'annualPremium':OldPremium),JSON_OBJECT(N'annualPremium':NewPremium,N'source':N'Exact linked bind/quote consensus'),SYSUTCDATETIME(),0 FROM @Changed;

UPDATE e SET PayloadJson=JSON_MODIFY(JSON_MODIFY(e.PayloadJson,N'$.carrierId',CONVERT(nvarchar(36),p.CarrierId)),N'$.annualPremium',pt.WrittenPremium),
	ErrorDetails=CONCAT(N'Accounting remains held: verify billing, fees, taxes and commission before release.',
		CASE WHEN NOT EXISTS(SELECT 1 FROM Agency.Carrier c WHERE c.TenantId=p.TenantId AND c.CarrierId=p.CarrierId AND c.IsDeleted=0) THEN N' Missing exact tenant-scoped carrier source.' ELSE N'' END,
		CASE WHEN pt.WrittenPremium IS NULL OR pt.WrittenPremium<=0 THEN N' No positive authoritative linked premium.' ELSE N'' END),ModifiedDateUtc=SYSUTCDATETIME()
FROM Accounting.PolicyCreatedEvent e JOIN Policy.PolicyTerm pt ON pt.TenantId=e.TenantId AND pt.PolicyId=e.PolicyId AND pt.PolicyTermId=e.PolicyTermId AND pt.IsDeleted=0
JOIN Submissions.BoundPolicy p ON p.TenantId=pt.TenantId AND p.PolicyId=pt.PolicyId AND p.IsDeleted=0
WHERE e.StatusCode=N'ConfigurationRequired' AND JSON_VALUE(e.PayloadJson,N'$.seedSource')=N'ExistingBoundPolicyBackfill' AND e.IsDeleted=0;
COMMIT;
