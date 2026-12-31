SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
IF OBJECT_ID('Agency.CarrierIntegrityCase','U') IS NULL
BEGIN
	CREATE TABLE Agency.CarrierIntegrityCase (
		CaseId uniqueidentifier NOT NULL DEFAULT NEWID() PRIMARY KEY,
		TenantId uniqueidentifier NOT NULL REFERENCES Core.Tenant(TenantId),
		Kind varchar(24) NOT NULL, EntityType varchar(24) NOT NULL, EntityId uniqueidentifier NOT NULL,
		SourceCarrierId uniqueidentifier NULL, TargetCarrierId uniqueidentifier NULL,
		Evidence nvarchar(max) NOT NULL, Snapshot nvarchar(max) NOT NULL,
		StatusCode varchar(16) NOT NULL CHECK (StatusCode IN ('Pending','Applied','Review','Rejected','Closed')),
		CreatedDateUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId uniqueidentifier NOT NULL REFERENCES IAM.[User](UserId),
		ModifiedDateUtc datetime2 NULL, ModifiedByUserId uniqueidentifier NULL REFERENCES IAM.[User](UserId), IsDeleted bit NOT NULL DEFAULT 0,
		CONSTRAINT UQ_CarrierIntegrityCase UNIQUE(TenantId,CaseId),
		CONSTRAINT CK_CarrierIntegrityDecision CHECK (StatusCode NOT IN ('Applied','Review','Rejected','Closed') OR (ModifiedByUserId IS NOT NULL AND ModifiedByUserId<>CreatedByUserId))
	);
	CREATE UNIQUE INDEX UX_CarrierIntegrityPending ON Agency.CarrierIntegrityCase(TenantId,Kind,EntityType,EntityId) WHERE StatusCode='Pending' AND IsDeleted=0;
	CREATE INDEX IX_CarrierIntegrityQueue ON Agency.CarrierIntegrityCase(TenantId,CreatedDateUtc DESC) INCLUDE(StatusCode,EntityId);
	CREATE TABLE Agency.CarrierIntegrityEvent (
		EventId uniqueidentifier NOT NULL DEFAULT NEWID() PRIMARY KEY,
		TenantId uniqueidentifier NOT NULL, CaseId uniqueidentifier NOT NULL,
		StatusCode varchar(16) NOT NULL, Reason nvarchar(1000) NOT NULL CHECK(LEN(LTRIM(RTRIM(Reason)))>0),
		CreatedDateUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId uniqueidentifier NOT NULL REFERENCES IAM.[User](UserId),
		ModifiedDateUtc datetime2 NULL, ModifiedByUserId uniqueidentifier NULL, IsDeleted bit NOT NULL DEFAULT 0,
		FOREIGN KEY(TenantId,CaseId) REFERENCES Agency.CarrierIntegrityCase(TenantId,CaseId),
		UNIQUE(TenantId,CaseId,StatusCode)
	);
END;
GO
CREATE OR ALTER TRIGGER Agency.CarrierIntegrityEventImmutable ON Agency.CarrierIntegrityEvent INSTEAD OF UPDATE, DELETE AS
BEGIN
	THROW 53500,'Carrier integrity history is append-only.',1;
END;
GO
CREATE OR ALTER VIEW Agency.CarrierIntegrityStatus AS
SELECT Code,Label FROM (VALUES ('Pending','Awaiting approval'),('Applied','Repair applied'),('Review','Manual review'),('Rejected','Rejected'),('Closed','Verified resolved')) s(Code,Label);
GO
CREATE OR ALTER VIEW Agency.CarrierIntegrityFinding AS
WITH refs AS (
	SELECT m.TenantId,'Market' EntityType,m.SubmissionMarketId EntityId,m.CarrierId,CONVERT(nvarchar(300),CONCAT(s.SubmissionNumber,' · ',m.Status)) Reference
	FROM Submissions.SubmissionMarket m JOIN Submissions.Submission s ON s.SubmissionId=m.SubmissionId AND s.TenantId=m.TenantId AND s.IsDeleted=0 WHERE m.IsDeleted=0
	UNION ALL SELECT s.TenantId,'Quote',q.QuoteId,q.CarrierId,CONCAT(q.QuoteNumber,' · ',s.SubmissionNumber)
	FROM Submissions.Quote q JOIN Submissions.Submission s ON s.SubmissionId=q.SubmissionId WHERE q.IsDeleted=0
	UNION ALL SELECT TenantId,'Bind',PolicyBindTransactionId,CarrierId,CONCAT(PolicyNumber,' · ',BindStatusCode) FROM Submissions.PolicyBindTransaction WHERE IsDeleted=0
	UNION ALL SELECT TenantId,'Policy',PolicyId,CarrierId,PolicyNumber FROM Submissions.BoundPolicy WHERE IsDeleted=0
	UNION ALL SELECT TenantId,'Market rule',MarketRuleId,CarrierId,CONCAT(RuleCode,' · ',LineOfBusiness) FROM Submissions.SubmissionMarketRule WHERE IsDeleted=0 AND IsActive=1 AND CarrierId IS NOT NULL
), mappings AS (
	SELECT TenantId,MappingId,InternalCode,CarrierName,CarrierNaic,
		COUNT(*) OVER(PARTITION BY TenantId,UPPER(TRIM(InternalCode)),COALESCE(NULLIF(LobCode,''),LineOfBusiness,''),COALESCE(NULLIF(DownloadFormatCode,''),DownloadFormat,'')) Copies
	FROM CRM.CarrierMapping WHERE IsActive=1 AND IsDeleted=0 AND NULLIF(TRIM(InternalCode),'') IS NOT NULL
)
SELECT r.TenantId,'Unresolved' Kind,'Unresolved carrier' Category,r.EntityType,r.EntityId,r.CarrierId,r.Reference,
	CONVERT(nvarchar(max),CONCAT('Missing carrier ',r.CarrierId,' for ',r.EntityType,' ',r.EntityId)) Evidence
FROM refs r WHERE NOT EXISTS(SELECT 1 FROM Core.Carrier c WHERE c.TenantId=r.TenantId AND c.CarrierId=r.CarrierId AND c.IsDeleted=0)
 AND NOT EXISTS(SELECT 1 FROM Agency.Carrier a WHERE a.TenantId=r.TenantId AND a.CarrierId=r.CarrierId AND a.IsDeleted=0)
UNION ALL SELECT m.TenantId,'Orphan','Orphaned market','Market',m.SubmissionMarketId,m.CarrierId,CONVERT(nvarchar(36),m.SubmissionMarketId),CONCAT('No active tenant submission for ',m.SubmissionId)
FROM Submissions.SubmissionMarket m WHERE m.IsDeleted=0 AND NOT EXISTS(SELECT 1 FROM Submissions.Submission s WHERE s.TenantId=m.TenantId AND s.SubmissionId=m.SubmissionId AND s.IsDeleted=0)
UNION ALL SELECT TenantId,'Duplicate','Duplicate mapping','CRM mapping',MappingId,NULL,CONCAT(InternalCode,' · ',CarrierName),CONCAT(Copies,' active mappings share code, line and format. NAIC: ',CarrierNaic) FROM mappings WHERE Copies>1
UNION ALL SELECT c.TenantId,'Duplicate','Duplicate mapping','Core carrier',c.CarrierId,c.CarrierId,CONCAT(c.CarrierCode,' · ',c.CarrierName),'Multiple active Core carriers share this code.'
FROM Core.Carrier c WHERE c.IsDeleted=0 AND c.IsActive=1 AND NULLIF(TRIM(c.CarrierCode),'') IS NOT NULL AND EXISTS(SELECT 1 FROM Core.Carrier d WHERE d.TenantId=c.TenantId AND d.CarrierCode=c.CarrierCode AND d.CarrierId<>c.CarrierId AND d.IsActive=1 AND d.IsDeleted=0)
UNION ALL SELECT a.TenantId,'Duplicate','Duplicate mapping','Agency carrier',a.CarrierId,a.CarrierId,a.CarrierName,CONCAT('Multiple active agency carriers share NAIC ',a.NaicCode)
FROM Agency.Carrier a WHERE a.IsActive=1 AND a.IsDeleted=0 AND NULLIF(TRIM(a.NaicCode),'') IS NOT NULL AND EXISTS(SELECT 1 FROM Agency.Carrier d WHERE d.TenantId=a.TenantId AND d.NaicCode=a.NaicCode AND d.CarrierId<>a.CarrierId AND d.IsActive=1 AND d.IsDeleted=0)
UNION ALL SELECT p.TenantId,'Ownership','Conflicting policy ownership','Policy',p.PolicyId,p.CarrierId,p.PolicyNumber,
	CONCAT('Policy account ',p.AccountId,'; carrier ',p.CarrierId,'; evidence: ',names.Sources,
		CASE WHEN s.AccountId<>p.AccountId OR b.AccountId<>p.AccountId THEN '; account mismatch' END,
		CASE WHEN q.CarrierId<>p.CarrierId OR b.CarrierId<>p.CarrierId OR m.CarrierId<>p.CarrierId THEN '; workflow carrier mismatch' END)
FROM Submissions.BoundPolicy p
LEFT JOIN Submissions.Submission s ON s.TenantId=p.TenantId AND s.SubmissionId=p.SubmissionId AND s.IsDeleted=0
LEFT JOIN Submissions.Quote q ON q.SubmissionId=s.SubmissionId AND q.QuoteId=p.QuoteId AND q.IsDeleted=0
LEFT JOIN Submissions.SubmissionMarket m ON m.TenantId=p.TenantId AND m.SubmissionId=s.SubmissionId AND m.SubmissionMarketId=q.SubmissionMarketId AND m.IsDeleted=0
LEFT JOIN Submissions.PolicyBindTransaction b ON b.TenantId=p.TenantId AND b.PolicyBindTransactionId=p.PolicyBindTransactionId AND b.IsDeleted=0
OUTER APPLY (SELECT COUNT(DISTINCT n.Name) Variants,STRING_AGG(CONVERT(nvarchar(max),CONCAT(n.Source,': ',n.Name)),N'; ') WITHIN GROUP(ORDER BY n.Source,n.Name) Sources FROM (
	SELECT 'Commission' Source,CarrierName Name FROM Commission.CommissionExpectedReceivable WHERE TenantId=p.TenantId AND PolicyId=p.PolicyId AND IsDeleted=0
	UNION SELECT 'Coverage',CarrierName FROM Policy.PolicyCoverageDetail WHERE TenantId=p.TenantId AND PolicyId=p.PolicyId AND IsDeleted=0
	UNION SELECT 'Renewal',Carrier FROM Renewal.RetentionCase WHERE TenantId=p.TenantId AND PolicyId=p.PolicyId AND IsDeleted=0
	UNION SELECT 'Endorsement',Carrier FROM Policy.PolicyEndorsement WHERE TenantId=p.TenantId AND PolicyId=p.PolicyId AND IsDeleted=0
	UNION SELECT 'Cancellation',Carrier FROM Policy.PolicyCancellation WHERE TenantId=p.TenantId AND PolicyId=p.PolicyId AND IsDeleted=0
	UNION SELECT 'Core',CarrierName FROM Core.Carrier WHERE TenantId=p.TenantId AND CarrierId=p.CarrierId AND IsDeleted=0
	UNION SELECT 'Agency',CarrierName FROM Agency.Carrier WHERE TenantId=p.TenantId AND CarrierId=p.CarrierId AND IsDeleted=0
) n WHERE NULLIF(TRIM(n.Name),'') IS NOT NULL) names
WHERE p.IsDeleted=0 AND (names.Variants>1 OR s.AccountId<>p.AccountId OR b.AccountId<>p.AccountId OR q.CarrierId<>p.CarrierId OR b.CarrierId<>p.CarrierId OR m.CarrierId<>p.CarrierId OR b.PolicyId<>p.PolicyId OR b.QuoteId<>p.QuoteId OR b.SubmissionId<>p.SubmissionId OR EXISTS(SELECT 1 FROM Commission.CommissionExpectedReceivable r WHERE r.TenantId=p.TenantId AND r.PolicyId=p.PolicyId AND r.IsDeleted=0 AND (r.AccountId<>p.AccountId OR r.CarrierId<>p.CarrierId)));
GO
CREATE OR ALTER VIEW Agency.VerifiedCarrierRepair AS
SELECT p.TenantId,p.PolicyId,p.PolicyNumber,p.AccountId,p.SubmissionId,p.QuoteId,p.PolicyBindTransactionId,m.SubmissionMarketId,
	   r.CommissionExpectedReceivableId,r.SourceLedgerId,p.CarrierId SourceCarrierId,c.CarrierId TargetCarrierId,c.CarrierName TargetName,c.CarrierCode,
	   p.AnnualPremium,p.BoundDateUtc,p.EffectiveDate,p.ExpirationDate,r.ExpectedCommissionAmount,r.ReceivedCommissionAmount,r.ReconciledCommissionAmount,
	   p.ModifiedDateUtc PolicyVersion,b.ModifiedDateUtc BindVersion,m.ModifiedDateUtc MarketVersion,q.ModifiedDateUtc QuoteVersion,r.ModifiedDateUtc ReceivableVersion
FROM Submissions.BoundPolicy p
JOIN Client.Account a ON a.TenantId=p.TenantId AND a.AccountId=p.AccountId AND a.IsDeleted=0
JOIN Submissions.Submission s ON s.TenantId=p.TenantId AND s.AccountId=p.AccountId AND s.SubmissionId=p.SubmissionId AND s.IsDeleted=0
JOIN Submissions.PolicyBindTransaction b ON b.TenantId=p.TenantId AND b.PolicyBindTransactionId=p.PolicyBindTransactionId AND b.PolicyId=p.PolicyId AND b.SubmissionId=p.SubmissionId AND b.AccountId=p.AccountId AND b.QuoteId=p.QuoteId AND b.CarrierId=p.CarrierId AND b.AnnualPremium=p.AnnualPremium AND b.BindStatusCode='Bound' AND b.IsDeleted=0
JOIN Submissions.Quote q ON q.QuoteId=p.QuoteId AND q.SubmissionId=p.SubmissionId AND q.CarrierId=p.CarrierId AND q.AnnualPremium=p.AnnualPremium AND q.IsDeleted=0 AND q.QuoteRequestId IS NULL
JOIN Submissions.SubmissionMarket m ON m.TenantId=p.TenantId AND m.SubmissionMarketId=q.SubmissionMarketId AND m.SubmissionId=p.SubmissionId AND m.CarrierId=p.CarrierId AND m.IsDeleted=0
JOIN Commission.CommissionExpectedReceivable r ON r.TenantId=p.TenantId AND r.AccountId=p.AccountId AND r.PolicyId=p.PolicyId AND r.PolicyNumber=p.PolicyNumber AND r.CarrierId=p.CarrierId AND r.PremiumAmount=p.AnnualPremium AND r.EffectiveDate=CONVERT(date,p.BoundDateUtc) AND r.IsDeleted=0
JOIN Commission.CommissionLedger l ON l.TenantId=p.TenantId AND l.CommissionId=r.SourceLedgerId AND l.Carrier=r.CarrierName AND l.PolicyNumber=p.PolicyNumber AND l.GrossAmount=p.AnnualPremium AND CONVERT(date,l.TransactionDate)=CONVERT(date,p.BoundDateUtc) AND l.IsDeleted=0
JOIN Core.Carrier c ON c.TenantId=p.TenantId AND c.CarrierName=r.CarrierName AND c.IsActive=1 AND c.IsDeleted=0 AND NULLIF(TRIM(c.CarrierCode),'') IS NOT NULL
WHERE p.IsDeleted=0 AND p.AnnualPremium>0 AND NOT EXISTS(SELECT 1 FROM Core.Carrier WHERE CarrierId=p.CarrierId)
 AND NOT EXISTS(SELECT 1 FROM Agency.Carrier WHERE CarrierId=p.CarrierId OR (CarrierId=c.CarrierId AND (TenantId<>p.TenantId OR CarrierName<>c.CarrierName)))
 AND NOT EXISTS(SELECT 1 FROM Core.Carrier d WHERE d.TenantId=p.TenantId AND d.CarrierId<>c.CarrierId AND (d.CarrierName=c.CarrierName OR d.CarrierCode=c.CarrierCode) AND d.IsDeleted=0)
 AND (SELECT COUNT(*) FROM CRM.CarrierMapping cm WHERE cm.TenantId=p.TenantId AND cm.InternalCode=c.CarrierCode AND cm.IsActive=1 AND cm.IsDeleted=0)=1
 AND EXISTS(SELECT 1 FROM CRM.CarrierMapping cm WHERE cm.TenantId=p.TenantId AND cm.InternalCode=c.CarrierCode AND cm.CarrierName=c.CarrierName AND cm.IsActive=1 AND cm.IsDeleted=0)
 AND EXISTS(SELECT 1 FROM Policy.PolicyEndorsement e WHERE e.TenantId=p.TenantId AND e.PolicyId=p.PolicyId AND e.AccountId=p.AccountId AND e.Carrier=c.CarrierName AND e.IsDeleted=0)
 AND EXISTS(SELECT 1 FROM Renewal.RetentionCase e WHERE e.TenantId=p.TenantId AND e.PolicyId=p.PolicyId AND e.AccountId=p.AccountId AND e.Carrier=c.CarrierName AND e.IsDeleted=0)
 AND NOT EXISTS(SELECT 1 FROM Agency.CarrierIntegrityFinding f WHERE f.TenantId=p.TenantId AND f.EntityId=p.PolicyId AND f.Kind='Ownership')
 AND NOT EXISTS(SELECT 1 FROM Commission.CommissionExpectedReceivable d WHERE d.TenantId=p.TenantId AND d.PolicyId=p.PolicyId AND d.IsDeleted=0 AND d.CommissionExpectedReceivableId<>r.CommissionExpectedReceivableId)
 AND NOT EXISTS(SELECT 1 FROM Commission.CommissionLedger d WHERE d.TenantId=p.TenantId AND d.PolicyNumber=p.PolicyNumber AND d.IsDeleted=0 AND d.Carrier<>c.CarrierName)
 AND NOT EXISTS(SELECT 1 FROM Submissions.SubmissionMarket d WHERE d.SubmissionId=s.SubmissionId AND d.CarrierId=c.CarrierId)
 AND NOT EXISTS(SELECT 1 FROM Submissions.Quote d WHERE d.SubmissionMarketId=m.SubmissionMarketId AND d.QuoteId<>q.QuoteId)
 AND NOT EXISTS(SELECT 1 FROM Submissions.PolicyBindTransaction d WHERE d.QuoteId=q.QuoteId AND d.PolicyBindTransactionId<>b.PolicyBindTransactionId)
 AND NOT EXISTS(SELECT 1 FROM Submissions.BoundPolicy d WHERE d.TenantId=p.TenantId AND d.PolicyId<>p.PolicyId AND (d.QuoteId=q.QuoteId OR (d.CarrierId=c.CarrierId AND d.PolicyNumber=p.PolicyNumber)))
 AND NOT EXISTS(SELECT 1 FROM Submissions.QuoteRequest WHERE SubmissionMarketId=m.SubmissionMarketId)
 AND NOT EXISTS(SELECT 1 FROM Submissions.QuoteRequestHistory WHERE SubmissionMarketId=m.SubmissionMarketId)
 AND NOT EXISTS(SELECT 1 FROM Submissions.CarrierTransmission WHERE SubmissionMarketId=m.SubmissionMarketId)
 AND NOT EXISTS(SELECT 1 FROM Submissions.CarrierInboundResponse WHERE SubmissionMarketId=m.SubmissionMarketId);
