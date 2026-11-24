-- Explicit additive update of the selected synthetic fixture only; never a general client-data migration.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
DECLARE @Tenant UNIQUEIDENTIFIER='da988708-62b2-4c14-956e-0baa43c9e902';
DECLARE @Title NVARCHAR(300)=N'SYNTHETIC TEST - Arroyo Vista Rentals v. Jordan Ellis - Los Angeles Residential Nonpayment';
DECLARE @Profile UNIQUEIDENTIFIER,@Matter UNIQUEIDENTIFIER,@Before NVARCHAR(MAX),@After NVARCHAR(MAX);
BEGIN TRY
 BEGIN TRANSACTION;
 SELECT @Profile=p.ProfileId,@Matter=m.DecisionMatterId FROM POLOXI.Legal_RPProfile p WITH(UPDLOCK,HOLDLOCK)
 JOIN POLOXI.Legal_DecisionMatter m ON m.TenantId=p.TenantId AND m.DecisionMatterId=p.MatterId
 JOIN POLOXI.Legal_MatterSubtype s ON s.MatterSubtypeId=m.MatterSubtypeId AND s.Code=N'LANDLORD_TENANT'
 WHERE p.TenantId=@Tenant AND m.Title=@Title AND p.IsDeleted=0 AND m.IsDeleted=0;
 IF @Profile IS NULL THROW 51023,'Exact tenant-scoped synthetic landlord fixture is required.',1;
 IF EXISTS(SELECT 1 FROM POLOXI.Legal_RPChange WHERE TenantId=@Tenant AND ProfileId=@Profile AND ChangeKind=N'TEST_PROFILE_EXPANSION_0507')
 BEGIN
  COMMIT TRANSACTION;
  SELECT N'Existing expansion; preserved all user changes.' Result;
  RETURN;
 END;
 SELECT @Before=(SELECT p.Summary,p.DecisionContractCode,
 JSON_QUERY((SELECT r.RecordId,r.SectionCode,r.Title,r.SourceReference,r.SourceVersionId,r.SourcePassageId,
 JSON_QUERY((SELECT v.FieldCode,v.TextValue,v.DateValue,v.NumberValue FROM POLOXI.Legal_RPValue v WHERE v.TenantId=r.TenantId AND v.RecordId=r.RecordId AND v.IsDeleted=0 FOR JSON PATH)) [Values]
 FROM POLOXI.Legal_RPRecord r WHERE r.TenantId=p.TenantId AND r.ProfileId=p.ProfileId AND r.IsDeleted=0 FOR JSON PATH)) Records
 FROM POLOXI.Legal_RPProfile p WHERE p.ProfileId=@Profile AND p.TenantId=@Tenant FOR JSON PATH,WITHOUT_ARRAY_WRAPPER);
 DECLARE @Records TABLE(SeedKey INT PRIMARY KEY,RecordId UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID(),SectionCode NVARCHAR(60),Title NVARCHAR(200));
 INSERT @Records(SeedKey,SectionCode,Title) VALUES
 (1,N'TENANCY_PROTECTION',N'SYNTHETIC supplemental local/state protection review'),
 (2,N'RENT_TRANSACTION',N'SYNTHETIC August 2026 landlord rent charge'),
 (3,N'RENT_TRANSACTION',N'SYNTHETIC September 2026 landlord rent charge'),
 (4,N'RENT_TRANSACTION',N'SYNTHETIC tenant USD 1200 payment account - disputed'),
 (5,N'NOTICE',N'SYNTHETIC supplemental notice amount and delivery review'),
 (6,N'PROCEDURE',N'SYNTHETIC pre-filing eligibility and procedural review'),
 (7,N'EVIDENCE_REVIEW',N'SYNTHETIC ledger/payment conflicting source review'),
 (8,N'PROPERTY',N'SYNTHETIC supplemental property applicability facts'),
 (9,N'CHRONOLOGY',N'SYNTHETIC tenant water-intrusion complaint account'),
 (10,N'CHRONOLOGY',N'SYNTHETIC landlord inspection account'),
 (11,N'DISCOVERY',N'SYNTHETIC missing authentic sources and preservation review');
 DECLARE @Values TABLE(SeedKey INT,FieldCode NVARCHAR(80),TextValue NVARCHAR(4000),DateValue DATE,NumberValue DECIMAL(18,4));
 INSERT @Values(SeedKey,FieldCode,TextValue) VALUES
 (1,N'TENANCY_PROTECTION_KIND',N'RENT_CONTROL'),(1,N'TENANCY_APPLICABILITY',N'UNKNOWN'),
 (1,N'TENANCY_AUTHORITY',N'Los Angeles municipal rent regulation/just-cause and California tenant protections require current jurisdiction-specific review. No ordinance section, threshold or exemption is assumed.'),
 (1,N'TENANCY_PROPERTY_FACTS',N'Synthetic residential Test Unit 2B, Los Angeles. Construction year, first certificate of occupancy, unit count and exact municipal boundary are unknown.'),
 (1,N'TENANCY_OWNER_FACTS',N'Fictional Arroyo Vista Rentals LLC claims landlord capacity. Ownership chain, entity members, owner occupancy and authority remain unverified.'),
 (1,N'TENANCY_EXEMPTION',N'No exemption claimed or established by this fixture. Obtain applicable authority and actual ownership/building facts.'),
 (1,N'TENANCY_EXEMPTION_NOTICE',N'No authentic exemption notice or delivery proof supplied.'),
 (1,N'TENANCY_REGISTRATION',N'Registration, fees, certificates and compliance are unknown.'),
 (1,N'TENANCY_PROTECTED_CONDUCT',N'Tenant alleges water intrusion reported July 20, 2026 before the rent dispute. This does not establish retaliation, a qualifying complaint or a habitability defense.'),
 (1,N'TENANCY_CONFLICTS',N'Local/state applicability and just-cause prerequisites unresolved. Synthetic accounts are not verification of coverage or exemption.'),
 (2,N'RENT_TRANSACTION_KIND',N'CHARGE'),(2,N'RENT_TRANSACTION_CURRENCY',N'USD'),(2,N'RENT_TRANSACTION_STATUS',N'CLAIMED'),
 (2,N'RENT_TRANSACTION_PARTIES',N'Fictional landlord charges fictional tenant Jordan Ellis.'),
 (2,N'RENT_TRANSACTION_ACCOUNT',N'Landlord alleges August rent USD 2400. Actual lease and authentic ledger unavailable; tenant alleges a partial payment separately recorded. No fees or automatic lawful balance computed.'),
 (3,N'RENT_TRANSACTION_KIND',N'CHARGE'),(3,N'RENT_TRANSACTION_CURRENCY',N'USD'),(3,N'RENT_TRANSACTION_STATUS',N'CLAIMED'),
 (3,N'RENT_TRANSACTION_ACCOUNT',N'Landlord alleges September rent USD 2400. Together with August, gross allegation is USD 4800 before disputed credits/defenses. Not an established debt.'),
 (4,N'RENT_TRANSACTION_KIND',N'PAYMENT'),(4,N'RENT_TRANSACTION_CURRENCY',N'USD'),(4,N'RENT_TRANSACTION_STATUS',N'DISPUTED'),
 (4,N'RENT_TRANSACTION_REFERENCE',N'TEST-PAYMENT-1200 is fictional; not a bank transaction identifier.'),
 (4,N'RENT_TRANSACTION_PARTIES',N'Jordan Ellis alleges payment to landlord; recipient identity and actual receipt unconfirmed.'),
 (4,N'RENT_TRANSACTION_ACCOUNT',N'Tenant alleges USD 1200 payment August 15, 2026. Landlord has not confirmed receipt/allocation. If substantiated, illustrative arithmetic is 4800 minus 1200 = 3600 before other adjustments; do not treat this as a legally demandable amount.'),
 (5,N'NOTICE_KIND',N'DEFAULT'),(5,N'SERVICE_METHOD',N'POSTING'),(5,N'NOTICE_AMOUNT_CURRENCY',N'USD'),
 (5,N'NOTICE_RECIPIENT',N'Jordan Ellis (fictional)'),
 (5,N'NOTICE_DETAILS',N'Supplemental review of alleged October 5 notice. Original linked record and source associations are unchanged. No authentic signed notice supplied.'),
 (5,N'NOTICE_RENT_PERIOD',N'Purported demand USD 4800 for August and September 2026 rent. Tenant disputes USD 1200 credit; fees/interest/deposit offsets excluded from illustrative account.'),
 (5,N'NOTICE_DELIVERY_ATTEMPTS',N'Manager alleges posting and mailing October 5, 2026. Prior personal/substitute attempts, recipient, address, times and witnesses are not supplied.'),
 (5,N'NOTICE_MAILING',N'October 5 mailing alleged; authentic receipt, address confirmation and proof absent.'),
 (5,N'NOTICE_PAYMENT_INSTRUCTIONS',N'Actual notice payment instructions and availability are unknown. No service-ready form is produced.'),
 (5,N'NOTICE_TIME_COMPUTATION',N'No cure deadline entered or computed. Governing rule, date exclusions, holidays, delivery consequences and actual notice require attorney review.'),
 (6,N'PROCEDURE_KIND',N'PREFILING'),
 (6,N'PROCEDURE_COURT',N'California Superior Court, Los Angeles; venue/department must be reviewed before any filing.'),
 (6,N'PROCEDURE_DETAILS',N'Synthetic pre-filing possession assessment only; no action filed, summons served, hearing scheduled, order entered or binding legal entitlement established.'),
 (6,N'PROCEDURE_JURISDICTION',N'Property location, party capacity, jurisdiction, venue and applicable local prerequisites need source-grounded review.'),
 (6,N'PROCEDURE_PRIOR_ACTIONS',N'Related actions, bankruptcy and stays unknown; absence is not assumed.'),
 (6,N'PROCEDURE_COMPLIANCE',N'Collect authentic lease/title/ledger/payment/repair/notice/service records and review protection applicability before filing.'),
 (7,N'EVIDENCE_REVIEW_KIND',N'CONFLICT'),(7,N'EVIDENCE_REVIEW_STATUS',N'PENDING'),
 (7,N'EVIDENCE_SOURCE_IDENTITY',N'Existing synthetic landlord ledger and tenant payment account are illustrative sources only; no authentic bank/receipt/custodian evidence supplied.'),
 (7,N'EVIDENCE_REVIEW_ACCOUNT',N'Landlord gross unpaid-rent allegation USD 4800 conflicts with tenant alleged USD 1200 omitted payment.'),
 (7,N'EVIDENCE_CONTRARY_ACCOUNT',N'Tenant claims credit; landlord receipt/allocation not confirmed. Both accounts require independent source verification; neither wins by being seeded.'),
 (7,N'EVIDENCE_REVIEW_GAPS',N'Obtain originals and reconcile identity, date, amount, recipient and allocation. Saved review does not promote evidence to VERIFIED.'),
 (8,N'ADDRESS',N'Fictional Los Angeles Test Unit 2B; no real street address'),(8,N'PROPERTY_CITY',N'Los Angeles'),(8,N'PROPERTY_COUNTRY',N'United States'),
 (8,N'PROPERTY_YEAR_BUILT',N'Unknown; no actual construction/certificate records supplied.'),
 (8,N'PROPERTY_UNIT_COUNT',N'Unknown; do not infer total units from the fictional unit label.'),
 (8,N'PROPERTY_CURRENT_OCCUPANCY',N'Jordan Ellis allegedly occupies fictional residential unit; actual possession evidence not authenticated.'),
 (8,N'PROPERTY_LOCATION_SOURCE',N'Fixture says Los Angeles; assessor parcel, legal description and precise municipal boundary remain unknown.'),
 (9,N'CHRONOLOGY_KIND',N'DISCOVERY'),(9,N'CHRONOLOGY_ACTORS',N'Jordan Ellis (fictional tenant)'),
 (9,N'CHRONOLOGY_ACCOUNT',N'Tenant alleges reporting water intrusion July 20, 2026; severity, duration, prior condition, receipt and authentic communications unknown.'),
  (10,N'CHRONOLOGY_KIND',N'OTHER'),(10,N'CHRONOLOGY_ACTORS',N'Fictional landlord manager'),
 (10,N'CHRONOLOGY_ACCOUNT',N'Landlord alleges inspection July 24, 2026; findings, repair invoices, photographs and access records absent.'),
  (11,N'DISCOVERY_KIND',N'RECORDS'),
 (11,N'DISCOVERY_SCOPE',N'Obtain authentic executed lease/amendments, title/authority, ledger, transaction receipts/bank records, repair communications, condition evidence, actual notice and service declarations; also building/registration/exemption records.'),
 (11,N'DISCOVERY_PRESERVATION',N'Preserve original versions, receipts, delivery metadata and custodians. Synthetic source links remain illustrative and cannot substitute for originals. No preservation notice is claimed sent.');
 INSERT @Values(SeedKey,FieldCode,DateValue) VALUES
 (2,N'RENT_TRANSACTION_DATE','2026-08-01'),(2,N'RENT_PERIOD_START','2026-08-01'),(2,N'RENT_PERIOD_END','2026-08-31'),
 (3,N'RENT_TRANSACTION_DATE','2026-09-01'),(3,N'RENT_PERIOD_START','2026-09-01'),(3,N'RENT_PERIOD_END','2026-09-30'),
 (4,N'RENT_TRANSACTION_DATE','2026-08-15'),(5,N'NOTICE_DATE','2026-10-05'),(5,N'SERVICE_DATE','2026-10-05'),
 (9,N'CHRONOLOGY_DATE','2026-07-20'),(10,N'CHRONOLOGY_DATE','2026-07-24');
 INSERT @Values(SeedKey,FieldCode,NumberValue) VALUES
 (2,N'RENT_TRANSACTION_AMOUNT',2400),(3,N'RENT_TRANSACTION_AMOUNT',2400),(4,N'RENT_TRANSACTION_AMOUNT',1200),(5,N'NOTICE_DEMANDED_AMOUNT',4800);
 IF EXISTS(SELECT 1 FROM @Values v JOIN @Records r ON r.SeedKey=v.SeedKey LEFT JOIN POLOXI.Legal_RPField f ON f.FieldCode=v.FieldCode AND f.SectionCode=r.SectionCode AND f.IsDeleted=0 WHERE f.FieldCode IS NULL)
 THROW 51024,'Profile completion configuration is missing or belongs to a different section.',1;
 IF EXISTS(SELECT 1 FROM @Values v JOIN POLOXI.Legal_RPField f ON f.FieldCode=v.FieldCode WHERE f.DataType=N'OPTION' AND NOT EXISTS(SELECT 1 FROM POLOXI.Legal_RPOption o WHERE o.FieldCode=f.FieldCode AND o.Code=v.TextValue AND o.IsDeleted=0 AND (o.TenantId=@Tenant OR o.TenantId IS NULL)))
 THROW 51025,'Fixture dropdown value is not configured.',1;
 -- Do not recreate similarly titled user records; skip that supplemental record entirely.
 DELETE v FROM @Values v JOIN @Records r ON r.SeedKey=v.SeedKey WHERE EXISTS(SELECT 1 FROM POLOXI.Legal_RPRecord x WHERE x.TenantId=@Tenant AND x.ProfileId=@Profile AND x.Title=r.Title AND x.IsDeleted=0);
 DELETE r FROM @Records r WHERE EXISTS(SELECT 1 FROM POLOXI.Legal_RPRecord x WHERE x.TenantId=@Tenant AND x.ProfileId=@Profile AND x.Title=r.Title AND x.IsDeleted=0);
 INSERT POLOXI.Legal_RPRecord(RecordId,ProfileId,SectionCode,Title,SourceReference,TenantId)
 SELECT RecordId,@Profile,SectionCode,Title,N'SYNTHETIC supplemental fixture; supplied test facts only. Added by explicit administrative script; actor not captured, no user impersonated.',@Tenant FROM @Records;
 INSERT POLOXI.Legal_RPValue(RecordId,FieldCode,TextValue,DateValue,NumberValue,TenantId)
 SELECT r.RecordId,v.FieldCode,v.TextValue,v.DateValue,v.NumberValue,@Tenant FROM @Values v JOIN @Records r ON r.SeedKey=v.SeedKey;
 SELECT @After=(SELECT p.Summary,p.DecisionContractCode,
 JSON_QUERY((SELECT r.RecordId,r.SectionCode,r.Title,r.SourceReference,r.SourceVersionId,r.SourcePassageId,
 JSON_QUERY((SELECT v.FieldCode,v.TextValue,v.DateValue,v.NumberValue FROM POLOXI.Legal_RPValue v WHERE v.TenantId=r.TenantId AND v.RecordId=r.RecordId AND v.IsDeleted=0 FOR JSON PATH)) [Values]
 FROM POLOXI.Legal_RPRecord r WHERE r.TenantId=p.TenantId AND r.ProfileId=p.ProfileId AND r.IsDeleted=0 FOR JSON PATH)) Records
 FROM POLOXI.Legal_RPProfile p WHERE p.ProfileId=@Profile AND p.TenantId=@Tenant FOR JSON PATH,WITHOUT_ARRAY_WRAPPER);
 INSERT POLOXI.Legal_RPChange(ProfileId,ChangeKind,BeforeJson,AfterJson,TenantId)
 VALUES(@Profile,N'TEST_PROFILE_EXPANSION_0507',@Before,@After,@Tenant);
 COMMIT TRANSACTION;
 SELECT @Matter DecisionMatterId,(SELECT COUNT(*) FROM @Records) AddedRecords,(SELECT COUNT(*) FROM @Values) AddedValues;
END TRY
BEGIN CATCH
 IF @@TRANCOUNT>0 ROLLBACK TRANSACTION;
 THROW;
END CATCH;
