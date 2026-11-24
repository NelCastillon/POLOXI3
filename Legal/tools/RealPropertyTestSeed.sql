-- Explicit synthetic fixture for the user-selected hosted tenant; not a migration or configuration seed.
-- Apply 0507 and run RealPropertyProfileSeedExpansion.sql to add audited supplemental profile records.
-- RealPropertyDocumentSeed creates direct-insert UI/repository fixtures; see its README for lifecycle boundaries.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
DECLARE @Tenant UNIQUEIDENTIFIER='da988708-62b2-4c14-956e-0baa43c9e902';
DECLARE @Title NVARCHAR(300)=N'SYNTHETIC TEST - Arroyo Vista Rentals v. Jordan Ellis - Los Angeles Residential Nonpayment';
DECLARE @Matter UNIQUEIDENTIFIER,@Profile UNIQUEIDENTIFIER;
BEGIN TRY
 BEGIN TRANSACTION;
 SELECT @Matter=DecisionMatterId FROM POLOXI.Legal_DecisionMatter WITH(UPDLOCK,HOLDLOCK)
 WHERE TenantId=@Tenant AND Title=@Title AND IsDeleted=0;
 IF @Matter IS NOT NULL
 BEGIN
  COMMIT TRANSACTION;
  SELECT @Matter AS DecisionMatterId,N'Existing synthetic case; no changes made.' AS Result;
  RETURN;
 END;
 IF NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionMatter WHERE TenantId=@Tenant AND IsDeleted=0)
  THROW 51010,'Selected tenant must already have active cases.',1;
 DECLARE @Type UNIQUEIDENTIFIER=(SELECT TOP(1) MatterTypeId FROM POLOXI.Legal_MatterType WHERE Code=N'REAL_PROPERTY' AND IsDeleted=0 AND (TenantId=@Tenant OR TenantId IS NULL) ORDER BY CASE WHEN TenantId=@Tenant THEN 0 ELSE 1 END);
 DECLARE @Subtype UNIQUEIDENTIFIER=(SELECT TOP(1) MatterSubtypeId FROM POLOXI.Legal_MatterSubtype WHERE MatterTypeId=@Type AND Code=N'LANDLORD_TENANT' AND IsDeleted=0 AND (TenantId=@Tenant OR TenantId IS NULL) ORDER BY CASE WHEN TenantId=@Tenant THEN 0 ELSE 1 END);
 IF @Type IS NULL OR @Subtype IS NULL THROW 51011,'Canonical Real Property / Landlord Tenant configuration is required.',1;
 IF NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainPackDecisionContract c JOIN POLOXI.Legal_DecisionDomainPack p ON p.DecisionDomainPackId=c.DecisionDomainPackId WHERE p.PackCode=N'REAL_PROPERTY' AND c.ContractCode=N'RP_POSSESSION' AND c.IsActive=1 AND c.IsDeleted=0 AND p.IsDeleted=0 AND (p.TenantId=@Tenant OR p.TenantId IS NULL) AND (c.TenantId=@Tenant OR c.TenantId IS NULL))
  THROW 51012,'Configured possession decision question is required.',1;
 SET @Matter=NEWID(); SET @Profile=NEWID();
 INSERT POLOXI.Legal_DecisionMatter(DecisionMatterId,Title,MatterTypeCode,MatterTypeId,MatterSubtypeId,Subtype,Jurisdiction,State,County,CourtSystem,CourtLevel,GoverningLaw,Posture,MovingParty,RespondingParty,RequestedDisposition,Description,AdditionalNarrative,PracticeAreaCode,DomainPackCode,TenantId)
 VALUES(@Matter,@Title,N'REAL_PROPERTY',@Type,@Subtype,N'Landlord / Tenant Dispute',N'Los Angeles, California',N'California',N'Los Angeles',N'California state courts',N'Superior Court',N'California law; applicable Los Angeles municipal rules require verification',N'Pre-filing review; no lawsuit filed in synthetic scenario',N'Arroyo Vista Rentals LLC (fictional landlord)',N'Jordan Ellis (fictional tenant)',N'Assess whether to pursue possession for alleged residential rent nonpayment',N'SYNTHETIC TEST ONLY. Fictional residential landlord alleges rent nonpayment. Tenant disputes payment credits, habitability and notice. No actual people, property, documents or verified legal conclusions.',N'Landlord alleges unpaid August and September 2026 rent at USD 2400 per month, totaling USD 4800. Tenant alleges an uncredited USD 1200 payment and water intrusion reported before nonpayment. Purported notice was posted and mailed October 5, 2026. Rent-control coverage, just-cause requirements, service, demanded amount and cure computation remain unresolved. No filing deadline or entitlement is asserted. Actual lease, ledger, payment proof, repair communications and service evidence must be obtained before relying on this scenario.',N'REAL_PROPERTY',N'REAL_PROPERTY',@Tenant);
 INSERT POLOXI.Legal_RPProfile(ProfileId,MatterId,Summary,DecisionContractCode,TenantId)
 VALUES(@Profile,@Matter,N'SYNTHETIC landlord-perspective nonpayment scenario in Los Angeles, California. Alleged rent balance USD 4800; disputed credit USD 1200. Habitability, notice sufficiency, municipal protections and right to possession are unresolved. Every fact below is a supplied test assertion, not verified evidence.',N'RP_POSSESSION',@Tenant);
 CREATE TABLE #Records(SeedKey INT PRIMARY KEY,RecordId UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID(),SectionCode NVARCHAR(60),Title NVARCHAR(200));
 INSERT #Records(SeedKey,SectionCode,Title) VALUES
 (1,N'PROPERTY',N'Fictional Los Angeles residential unit'),
 (2,N'PARTIES',N'Arroyo Vista Rentals LLC - fictional landlord'),
 (3,N'PARTIES',N'Jordan Ellis - fictional tenant'),
 (4,N'LEASE',N'Synthetic residential lease and disputed habitability'),
 (5,N'NOTICE',N'Purported nonpayment notice - sufficiency unresolved'),
 (6,N'CLAIM',N'Landlord possession request and tenant defenses'),
 (7,N'FINANCIAL',N'Alleged rent ledger - payment credit disputed');
 CREATE TABLE #Values(SeedKey INT,FieldCode NVARCHAR(80),TextValue NVARCHAR(4000) NULL,DateValue DATE NULL,NumberValue DECIMAL(18,4) NULL);
 INSERT #Values(SeedKey,FieldCode,TextValue) VALUES
 (1,N'ADDRESS',N'Fictional test premises in Los Angeles, California; no real street address'),
 (1,N'PROPERTY_USE',N'RESIDENTIAL'),(1,N'PROPERTY_COUNTY',N'Los Angeles'),(1,N'PROPERTY_STATE',N'California'),(1,N'PROPERTY_UNIT',N'Test Unit 2B'),
 (1,N'LEGAL_DESCRIPTION',N'No parcel or legal description supplied. Ownership, construction date, exemptions and municipal coverage must be verified.'),
 (2,N'PARTY_NAME',N'Arroyo Vista Rentals LLC (fictional)'),(2,N'PARTY_ROLE',N'LANDLORD'),
 (2,N'PARTY_INTEREST',N'Synthetic lessor claiming rent and possession; ownership and authority not verified.'),
 (2,N'PARTY_AUTHORITY',N'No title, management agreement or authorized signatory evidence uploaded.'),
 (3,N'PARTY_NAME',N'Jordan Ellis (fictional)'),(3,N'PARTY_ROLE',N'TENANT'),
 (3,N'PARTY_INTEREST',N'Synthetic residential occupant disputing balance and notice.'),
 (3,N'PARTY_DISPUTE',N'Alleges an uncredited USD 1200 payment and unresolved water intrusion; assertions not verified.'),
 (4,N'LEASE_KIND',N'RESIDENTIAL'),(4,N'RENT_FREQUENCY',N'MONTHLY'),(4,N'LEASE_CURRENCY',N'USD'),
 (4,N'LEASE_PARTIES',N'Arroyo Vista Rentals LLC and Jordan Ellis, both fictional.'),
 (4,N'LEASE_TERMS',N'Synthetic written residential lease starts January 1, 2026 and ends December 31, 2026. Rent USD 2400 monthly, allegedly due on the first. Deposit USD 2400. No lease document uploaded; actual clauses and enforceability must be verified.'),
 (4,N'HABITABILITY',N'Tenant says water intrusion was reported July 20, 2026 and not fully repaired. Landlord says an inspection occurred July 24. Repair records, access history, severity and causation are missing; no finding of habitability breach.'),
 (4,N'RENT_CONTROLS',N'Los Angeles RSO, just-cause requirements and California tenant-protection coverage/exemptions are unresolved. Construction date, registration, ownership and exemption notices must be checked; no exemption is assumed.'),
 (5,N'NOTICE_KIND',N'DEFAULT'),(5,N'SERVICE_METHOD',N'POSTING'),(5,N'NOTICE_RECIPIENT',N'Jordan Ellis (fictional)'),
 (5,N'NOTICE_DETAILS',N'Synthetic landlord account: purported notice to pay rent or quit dated October 5, 2026 demanded USD 4800 and was posted and mailed that day. No signed notice, mailing evidence, attempts at other service or proof of service uploaded. Validity is unresolved.'),
 (5,N'NOTICE_AUTHORITY',N'Applicable California notice/service rules and Los Angeles protections require current authority and case-specific verification. No legal citation or service conclusion is supplied.'),
 (5,N'NOTICE_CURE',N'No cure deadline is calculated. Exact notice text, payment instructions, required exclusions, disputed credit and legally applicable time computation must be reviewed.'),
 (5,N'NOTICE_SERVER',N'Fictional property manager; identity and service testimony not supplied.'),
 (6,N'RELIEF_KIND',N'POSSESSION'),
 (6,N'CLAIM_BASIS',N'Landlord asks whether a residential nonpayment possession action is supportable. Alleged USD 4800 unpaid rent remains disputed. No suit filed; no entitlement, legal readiness or outcome assumed.'),
 (6,N'DEFEATING_CONDITIONS',N'Potential issues: omitted USD 1200 payment credit; defective notice amount or service; habitability defense; applicable rent-control/just-cause protections; ownership/authority defects. These are review issues, not established defenses.'),
 (6,N'CLAIM_POSTURE',N'Pre-filing evidence and legal review only; no hearing date or court case number.'),
 (6,N'CLAIM_BURDEN',N'Allocation and elements require California/local authority review; possession, debt and defenses require separate evidence attribution.'),
 (6,N'CLAIM_REMEDY_LIMITS',N'No self-help eviction, lockout or utility interruption proposed. Any possession remedy requires lawful process. Fees, interest and damages are not added to this test balance.'),
 (7,N'LOSS_KIND',N'RENT'),(7,N'CURRENCY',N'USD'),
 (7,N'CALCULATION',N'Landlord scenario: August 2026 rent USD 2400 plus September 2026 rent USD 2400 = USD 4800 gross allegation. Tenant alleges USD 1200 uncredited payment; if substantiated, arithmetic remainder USD 3600 before other adjustments. This is not an admitted debt or legally valid notice amount; no fees, interest or deposit offsets included.'),
 (7,N'VALUATION_METHOD',N'Illustrative ledger arithmetic only. Obtain actual ledger, receipts, bank/payment records and lease terms; reconcile tenant credits and claimed offsets.');
 INSERT #Values(SeedKey,FieldCode,DateValue) VALUES
 (4,N'LEASE_START','20260101'),(4,N'LEASE_END','20261231'),(4,N'POSSESSION_DATE','20260101'),(4,N'LEASE_BREACH_DATE','20260801'),
 (5,N'NOTICE_DATE','20261005'),(5,N'SERVICE_DATE','20261005'),(7,N'LOSS_START','20260801'),(7,N'LOSS_END','20260930');
 INSERT #Values(SeedKey,FieldCode,NumberValue) VALUES(4,N'MONTHLY_RENT',2400),(4,N'DEPOSIT',2400),(7,N'AMOUNT',4800);
 IF EXISTS(SELECT 1 FROM #Values v JOIN #Records r ON r.SeedKey=v.SeedKey LEFT JOIN POLOXI.Legal_RPField f ON f.FieldCode=v.FieldCode AND f.SectionCode=r.SectionCode AND f.IsDeleted=0 AND (f.TenantId IS NULL OR f.TenantId=@Tenant) WHERE f.FieldCode IS NULL OR (f.DataType=N'OPTION' AND NOT EXISTS(SELECT 1 FROM POLOXI.Legal_RPOption o WHERE o.FieldCode=v.FieldCode AND o.Code=v.TextValue AND o.IsDeleted=0 AND (o.TenantId IS NULL OR o.TenantId=@Tenant))))
  THROW 51013,'Synthetic values must match existing database fields and options.',1;
 IF EXISTS(SELECT 1 FROM #Records r JOIN POLOXI.Legal_RPField f ON f.SectionCode=r.SectionCode AND f.IsRequired=1 AND f.IsDeleted=0 AND (f.TenantId IS NULL OR f.TenantId=@Tenant) WHERE NOT EXISTS(SELECT 1 FROM #Values v WHERE v.SeedKey=r.SeedKey AND v.FieldCode=f.FieldCode))
  THROW 51014,'Required dossier field missing.',1;
 INSERT POLOXI.Legal_RPRecord(RecordId,ProfileId,SectionCode,Title,SourceReference,TenantId)
 SELECT RecordId,@Profile,SectionCode,Title,N'SYNTHETIC SCENARIO NOTE ONLY - no uploaded document or verified provenance',@Tenant FROM #Records;
 INSERT POLOXI.Legal_RPValue(ValueId,RecordId,FieldCode,TextValue,DateValue,NumberValue,TenantId)
 SELECT NEWID(),r.RecordId,v.FieldCode,v.TextValue,v.DateValue,v.NumberValue,@Tenant FROM #Values v JOIN #Records r ON r.SeedKey=v.SeedKey;
 INSERT POLOXI.Legal_RPChange(ProfileId,ChangeKind,AfterJson,TenantId)
 SELECT @Profile,N'TEST_SEED',
 (SELECT p.Summary,p.DecisionContractCode,N'User-requested administrative synthetic test seed; no signed-in actor impersonated.' AS SeedOrigin,
 JSON_QUERY((SELECT r.RecordId,r.SectionCode,r.Title,r.SourceReference,r.IsDeleted,
 JSON_QUERY((SELECT v.FieldCode,v.TextValue,v.DateValue,v.NumberValue,v.IsDeleted FROM POLOXI.Legal_RPValue v WHERE v.TenantId=r.TenantId AND v.RecordId=r.RecordId FOR JSON PATH)) AS [Values]
 FROM POLOXI.Legal_RPRecord r WHERE r.TenantId=p.TenantId AND r.ProfileId=p.ProfileId FOR JSON PATH)) AS Records
 FOR JSON PATH,WITHOUT_ARRAY_WRAPPER),@Tenant FROM POLOXI.Legal_RPProfile p WHERE p.ProfileId=@Profile AND p.TenantId=@Tenant;
 COMMIT TRANSACTION;
 SELECT @Matter AS DecisionMatterId,@Profile AS ProfileId,(SELECT COUNT(*) FROM #Records) AS RecordCount,(SELECT COUNT(*) FROM #Values) AS FieldCount,N'Synthetic test matter created.' AS Result;
END TRY
BEGIN CATCH
 IF @@TRANCOUNT>0 ROLLBACK TRANSACTION;
 THROW;
END CATCH;
