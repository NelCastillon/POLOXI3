SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
INSERT POLOXI.Legal_DecisionDomainPackDocumentType
	(DecisionDomainPackId,DocumentTypeCode,Name,Description,SortOrder,TenantId,CreatedDateUtc,CreatedByUserId,ModifiedDateUtc,ModifiedByUserId,IsDeleted)
SELECT p.DecisionDomainPackId,N'SYNTHETIC_CASE_ACCOUNT',N'Synthetic case account',
	N'Explicit test-only reproduction of supplied profile facts; not an authentic incident, medical, policy or property instrument. Extraction does not verify factual truth or legal sufficiency.',900,p.TenantId,SYSUTCDATETIME(),NULL,NULL,NULL,0
FROM POLOXI.Legal_DecisionDomainPack p
WHERE p.PackCode IN (N'PERSONAL_INJURY',N'REAL_PROPERTY') AND p.IsDeleted=0
  AND NOT EXISTS (SELECT 1 FROM POLOXI.Legal_DecisionDomainPackDocumentType d
	  WHERE d.DecisionDomainPackId=p.DecisionDomainPackId AND d.DocumentTypeCode=N'SYNTHETIC_CASE_ACCOUNT'
		AND (d.TenantId=p.TenantId OR (d.TenantId IS NULL AND p.TenantId IS NULL)) AND d.IsDeleted=0);
COMMIT TRANSACTION;
