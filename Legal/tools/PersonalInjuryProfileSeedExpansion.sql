-- Explicit additive supplement of the deterministic fictional Harper fixture only.
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @Matter UNIQUEIDENTIFIER='A3000002-0000-0000-0000-000000000001';
DECLARE @Tenant UNIQUEIDENTIFIER='DA988708-62B2-4C14-956E-0BAA43C9E902';
IF NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionMatter WHERE DecisionMatterId=@Matter AND TenantId=@Tenant AND IsDeleted=0 AND Title=N'Harper v. Voss Grocery - Premises Liability Slip and Fall')
 THROW 51027,'Exact fictional Harper fixture is required; no other PI cases may be supplemented.',1;
DECLARE @Facts TABLE(FieldCode NVARCHAR(80),Value NVARCHAR(4000));
INSERT @Facts VALUES
(N'INCIDENT_SOURCE',N'SYNTHETIC TEST ONLY. Existing incident accounts are illustrative; authentic report identifiers, originals, reporting agency and custodian records remain unverified.'),
(N'DUTY_RELATIONSHIP',N'SYNTHETIC TEST ONLY. Fictional grocery-premises claim; actual control, ownership, inspection responsibility and applicable duty must be established from sources.'),
(N'NOTICE_FACTS',N'SYNTHETIC TEST ONLY. Claimed hazard duration and employee observations require source-specific review. Actual/constructive notice is not established by seed data.'),
(N'LIABILITY_CONFLICTS',N'SYNTHETIC TEST ONLY. Preserve existing incident allegations; compare actual witness, video, inspection and maintenance accounts before resolving fault.'),
(N'PREMISES_HAZARD',N'SYNTHETIC TEST ONLY. Existing slip/fall account describes a claimed premises hazard. Condition, duration, warnings, control and opportunity to remedy remain supplied allegations.'),
(N'PREMISES_ENTRY_STATUS',N'SYNTHETIC TEST ONLY. Entry purpose, permission and warning knowledge require corroboration; no legal visitor classification is assumed.'),
(N'CAUSATION_MECHANISM',N'SYNTHETIC TEST ONLY. Preserve existing reported fall/injury facts. Medical causation, baseline and alternative causes require qualified source review.'),
(N'PRIOR_CONDITIONS',N'SYNTHETIC TEST ONLY. Prior conditions, earlier accidents and baseline function are unknown unless documented in the existing profile; absence is not inferred.'),
(N'MEDICAL_CAUSATION_CONFLICTS',N'SYNTHETIC TEST ONLY. Actual medical records and qualified opinions are needed; seeded diagnoses and treatment do not establish causation or permanency.'),
(N'WAGE_LOSS_BASIS',N'SYNTHETIC TEST ONLY. Existing damages amounts are retained; payroll, tax records, missed-work periods, restrictions and opposing calculations need reconciliation.'),
(N'COVERAGE_LAYERS',N'SYNTHETIC TEST ONLY. Existing policy values remain illustrative; obtain actual primary/excess contracts, endorsements, insured identity and reservation sources.'),
(N'LIEN_RECONCILIATION',N'SYNTHETIC TEST ONLY. Existing lien rows are preserved. Current lien basis, benefit records and payoff evidence require independent verification.'),
(N'ACCRUAL_NOTICE_REVIEW',N'SYNTHETIC TEST ONLY. No limitation or notice deadline is calculated. Review source dates, governing law, accrual, tolling and procedural prerequisites.'),
(N'EVIDENCE_AUTHENTICITY',N'SYNTHETIC TEST ONLY. Supplemental profile accounts and existing synthetic documents are not authenticated evidence. No passage or proposition is promoted by this update.');
DECLARE @Json NVARCHAR(MAX);
SELECT @Json=COALESCE(SupplementalFactsJson,N'{}') FROM POLOXI.Legal_DecisionPIMatterProfile WITH(UPDLOCK,HOLDLOCK)
WHERE DecisionMatterId=@Matter AND TenantId=@Tenant AND IsDeleted=0;
IF @Json IS NULL THROW 51028,'Existing fictional PI profile is required.',1;
IF EXISTS(SELECT 1 FROM @Facts f WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_PIProfileField d WHERE d.FieldCode=f.FieldCode AND d.IsDeleted=0))
 THROW 51029,'Supplemental PI field catalog must be applied first.',1;
DECLARE @Code NVARCHAR(80),@Value NVARCHAR(4000),@Added INT=0;
DECLARE fields CURSOR LOCAL FAST_FORWARD FOR SELECT FieldCode,Value FROM @Facts;
OPEN fields;
FETCH NEXT FROM fields INTO @Code,@Value;
WHILE @@FETCH_STATUS=0
BEGIN
 IF NOT EXISTS(SELECT 1 FROM OPENJSON(@Json) WHERE [key]=@Code)
 BEGIN
  SET @Json=JSON_MODIFY(@Json,N'$.'+@Code,@Value);
  SET @Added+=1;
 END;
 FETCH NEXT FROM fields INTO @Code,@Value;
END;
CLOSE fields;
DEALLOCATE fields;
IF @Added>0
 UPDATE POLOXI.Legal_DecisionPIMatterProfile SET SupplementalFactsJson=@Json,ModifiedDateUtc=SYSUTCDATETIME()
 WHERE DecisionMatterId=@Matter AND TenantId=@Tenant AND IsDeleted=0;
COMMIT TRANSACTION;
SELECT @Matter DecisionMatterId,@Added AddedSupplementalFields,N'Original profile columns, children, documents and decisions preserved; administrative actor not captured.' Result;
