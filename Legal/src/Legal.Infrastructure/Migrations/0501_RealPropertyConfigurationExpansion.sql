SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;

DECLARE @Pack UNIQUEIDENTIFIER = (SELECT DecisionDomainPackId FROM POLOXI.Legal_DecisionDomainPack WHERE PackCode=N'REAL_PROPERTY' AND TenantId IS NULL AND IsDeleted=0);
IF @Pack IS NULL OR OBJECT_ID(N'POLOXI.Legal_RPField', N'U') IS NULL
 THROW 51000, 'Real Property migration 0500 must be applied first.', 1;

-- Configuration only: no client records, fabricated evidence, legal deadlines or predetermined winners.
UPDATE POLOXI.Legal_DecisionDomainConcept
SET SourceClassCode=N'MATTER_DOCUMENT', ModifiedDateUtc=SYSUTCDATETIME()
WHERE DecisionDomainPackId=@Pack AND TenantId IS NULL AND IsDeleted=0
AND SourceClassCode=N'DOCUMENT' AND ConceptCode IN
(N'RP_PROPERTY',N'RP_PARTIES',N'RP_TITLE',N'RP_LEASE',N'RP_NOTICE',N'RP_BOUNDARY',N'RP_DEFECT',N'RP_CLAIM',N'RP_FINANCIAL',N'RP_DEADLINE');
INSERT POLOXI.Legal_RPSection(SectionCode,Name,Description,SubtypeCode,SortOrder)
SELECT v.* FROM (VALUES
(N'FINANCING',N'Financing, liens & foreclosure',N'Loan and security instruments, payoff, default, priority and sale records; validity and priority require source-grounded legal review.',NULL,110),
(N'LAND_USE',N'Land use & restrictions',N'Zoning, permits, covenants, association rules and governmental restrictions with issuing authority and effective dates.',NULL,120),
(N'EXPERT',N'Inspections, experts & condition',N'Inspection scope, qualifications, observations, methods, limitations and contradictory findings.',NULL,130),
(N'DISCOVERY',N'Discovery & evidence gaps',N'Requests, custodians, responses, disputed authenticity and preservation issues; a request is not evidence.',NULL,140),
(N'RESOLUTION',N'Resolution & implementation',N'Proposals, settlement terms, releases, performance and enforcement issues; proposed terms are not acceptance.',NULL,150),
(N'CHRONOLOGY',N'Events & chronology',N'Source-linked events, dates, participants and competing accounts without converting sequence into causation.',NULL,160)
) v(SectionCode,Name,Description,SubtypeCode,SortOrder)
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_RPSection s WHERE s.SectionCode=v.SectionCode);

INSERT POLOXI.Legal_RPField(FieldCode,SectionCode,Name,DataType,IsRequired,MaxLength,SortOrder)
SELECT v.* FROM (VALUES
(N'OWNERSHIP_FORM',N'PROPERTY',N'Claimed ownership form',N'OPTION',0,80,70),
(N'PROPERTY_UNIT',N'PROPERTY',N'Unit / building identifier',N'TEXT',0,160,80),
(N'PROPERTY_AREA',N'PROPERTY',N'Area and measurement units',N'TEXT',0,160,90),
(N'PROPERTY_INTEREST_DATE',N'PROPERTY',N'Claimed acquisition date',N'DATE',0,30,100),
(N'PARTY_AUTHORITY',N'PARTIES',N'Capacity, authorization and supporting source',N'MULTILINE',0,4000,50),
(N'PARTY_DISPUTE',N'PARTIES',N'Disputed identity, joinder or competing interest',N'MULTILINE',0,4000,60),
(N'INSTRUMENT_EXECUTED',N'TITLE',N'Execution date',N'DATE',0,30,70),
(N'TITLE_SEARCH_DATE',N'TITLE',N'Title search / commitment date',N'DATE',0,30,80),
(N'TITLE_EXCEPTION',N'TITLE',N'Exceptions, gaps and competing instruments',N'MULTILINE',0,4000,90),
(N'TITLE_POSSESSION',N'TITLE',N'Actual possession and adverse-claim history',N'MULTILINE',0,4000,100),
(N'LEASE_KIND',N'LEASE',N'Agreement category',N'OPTION',0,80,70),
(N'RENT_FREQUENCY',N'LEASE',N'Rent frequency',N'OPTION',0,80,80),
(N'LEASE_CURRENCY',N'LEASE',N'Rent / deposit currency',N'OPTION',0,80,90),
(N'LEASE_PARTIES',N'LEASE',N'Parties, guarantors and premises covered',N'MULTILINE',0,2000,100),
(N'LEASE_BREACH_DATE',N'LEASE',N'Alleged breach date',N'DATE',0,30,110),
(N'HABITABILITY',N'LEASE',N'Condition complaints, repairs and responses',N'MULTILINE',0,4000,120),
(N'RENT_CONTROLS',N'LEASE',N'Applicable local controls and source needing verification',N'MULTILINE',0,4000,130),
(N'NOTICE_AUTHORITY',N'NOTICE',N'Applicable notice authority and objections',N'MULTILINE',0,4000,70),
(N'NOTICE_CURE',N'NOTICE',N'Cure opportunity, claimed compliance and response',N'MULTILINE',0,4000,80),
(N'NOTICE_SERVER',N'NOTICE',N'Server / declarant and proof reference',N'TEXT',0,300,90),
(N'RIGHT_ORIGIN',N'BOUNDARY',N'Creating instrument, alleged origin and date',N'MULTILINE',0,4000,60),
(N'RIGHT_PARCELS',N'BOUNDARY',N'Benefited and burdened parcels',N'MULTILINE',0,2000,70),
(N'RIGHT_SCOPE',N'BOUNDARY',N'Location, width, purpose and scope limitations',N'MULTILINE',0,4000,80),
(N'RIGHT_PERMISSION',N'BOUNDARY',N'Permission, objections, continuity and interruptions',N'MULTILINE',0,4000,90),
(N'RIGHT_TERMINATION',N'BOUNDARY',N'Alleged abandonment, merger, release or termination',N'MULTILINE',0,4000,100),
(N'DEFECT_CONTRACT',N'DEFECT',N'Contract, warranties and scope of work',N'MULTILINE',0,4000,70),
(N'DEFECT_ACCEPTANCE',N'DEFECT',N'Substantial completion / acceptance source',N'MULTILINE',0,2000,80),
(N'DEFECT_NOTICE',N'DEFECT',N'Notice, inspection opportunity and pre-suit process',N'MULTILINE',0,4000,90),
(N'DEFECT_ALTERNATIVES',N'DEFECT',N'Alternative causes, maintenance and prior conditions',N'MULTILINE',0,4000,100),
(N'DEFECT_INSURANCE',N'DEFECT',N'Coverage, reservations, exclusions and policy references',N'MULTILINE',0,4000,110),
(N'CLAIM_POSTURE',N'CLAIM',N'Procedural posture and issue presented',N'MULTILINE',0,2000,40),
(N'CLAIM_BURDEN',N'CLAIM',N'Burden, standard and authority to verify',N'MULTILINE',0,4000,50),
(N'CLAIM_DEFENSE',N'CLAIM',N'Defense category',N'OPTION',0,80,60),
(N'CLAIM_REMEDY_LIMITS',N'CLAIM',N'Remedy prerequisites, scope and limitations',N'MULTILINE',0,4000,70),
(N'VALUATION_DATE',N'FINANCIAL',N'Valuation / estimate date',N'DATE',0,30,70),
(N'VALUATION_METHOD',N'FINANCIAL',N'Method, assumptions and alternatives',N'MULTILINE',0,4000,80),
(N'LOSS_MITIGATION',N'FINANCIAL',N'Mitigation, betterment, credits and duplicate recovery',N'MULTILINE',0,4000,90),
(N'DEADLINE_KIND',N'DEADLINE',N'Date / deadline category',N'OPTION',0,80,40),
(N'DEADLINE_TOLLING',N'DEADLINE',N'Tolling, accrual, extensions and disputed dates',N'MULTILINE',0,4000,50),
(N'DEADLINE_RESPONSIBLE',N'DEADLINE',N'Responsible person and review notes',N'TEXT',0,300,60),
(N'FINANCE_KIND',N'FINANCING',N'Financing / lien category',N'OPTION',1,80,10),
(N'FINANCE_PARTIES',N'FINANCING',N'Borrower, lender, beneficiary and trustee',N'MULTILINE',0,2000,20),
(N'FINANCE_INSTRUMENT',N'FINANCING',N'Instrument, recording and parcel references',N'MULTILINE',1,4000,30),
(N'FINANCE_BALANCE',N'FINANCING',N'Claimed outstanding balance',N'NUMBER',0,40,40),
(N'FINANCE_CURRENCY',N'FINANCING',N'Balance currency',N'OPTION',0,80,50),
(N'FINANCE_DEFAULT',N'FINANCING',N'Alleged default date',N'DATE',0,30,60),
(N'FINANCE_SALE',N'FINANCING',N'Scheduled / actual sale date',N'DATE',0,30,70),
(N'FINANCE_DISPUTE',N'FINANCING',N'Priority, payoff, assignment and sale disputes',N'MULTILINE',0,4000,80),
(N'LAND_USE_KIND',N'LAND_USE',N'Restriction / approval category',N'OPTION',1,80,10),
(N'LAND_USE_ISSUER',N'LAND_USE',N'Issuing authority / association',N'TEXT',0,300,20),
(N'LAND_USE_REFERENCE',N'LAND_USE',N'Ordinance, instrument or permit reference',N'TEXT',0,500,30),
(N'LAND_USE_EFFECTIVE',N'LAND_USE',N'Effective / issue date',N'DATE',0,30,40),
(N'LAND_USE_SCOPE',N'LAND_USE',N'Applicable parcels, restrictions and exceptions',N'MULTILINE',1,4000,50),
(N'LAND_USE_DISPUTE',N'LAND_USE',N'Compliance, enforcement and contrary authority',N'MULTILINE',0,4000,60),
(N'EXPERT_DISCIPLINE',N'EXPERT',N'Discipline',N'OPTION',1,80,10),
(N'EXPERT_NAME',N'EXPERT',N'Expert / inspector',N'TEXT',1,200,20),
(N'EXPERT_DATE',N'EXPERT',N'Inspection / report date',N'DATE',0,30,30),
(N'EXPERT_QUALIFICATION',N'EXPERT',N'Qualifications and scope',N'MULTILINE',0,2000,40),
(N'EXPERT_METHOD',N'EXPERT',N'Method, data and assumptions',N'MULTILINE',0,4000,50),
(N'EXPERT_FINDINGS',N'EXPERT',N'Findings and precise supporting passages',N'MULTILINE',1,4000,60),
(N'EXPERT_LIMITATIONS',N'EXPERT',N'Limitations, contrary findings and admissibility issues',N'MULTILINE',0,4000,70),
(N'DISCOVERY_KIND',N'DISCOVERY',N'Request category',N'OPTION',1,80,10),
(N'DISCOVERY_CUSTODIAN',N'DISCOVERY',N'Custodian / responding party',N'TEXT',0,300,20),
(N'DISCOVERY_SENT',N'DISCOVERY',N'Request date',N'DATE',0,30,30),
(N'DISCOVERY_RECEIVED',N'DISCOVERY',N'Response date',N'DATE',0,30,40),
(N'DISCOVERY_SCOPE',N'DISCOVERY',N'Request, response, missing items and objections',N'MULTILINE',1,4000,50),
(N'DISCOVERY_PRESERVATION',N'DISCOVERY',N'Preservation, authenticity and access restrictions',N'MULTILINE',0,4000,60),
(N'RESOLUTION_KIND',N'RESOLUTION',N'Resolution category',N'OPTION',1,80,10),
(N'RESOLUTION_DATE',N'RESOLUTION',N'Proposal / agreement date',N'DATE',0,30,20),
(N'RESOLUTION_PARTIES',N'RESOLUTION',N'Participating parties and authority',N'MULTILINE',0,2000,30),
(N'RESOLUTION_TERMS',N'RESOLUTION',N'Terms, conditions and acceptance evidence',N'MULTILINE',1,4000,40),
(N'RESOLUTION_PERFORMANCE',N'RESOLUTION',N'Performance, releases, recording and enforcement',N'MULTILINE',0,4000,50),
(N'CHRONOLOGY_KIND',N'CHRONOLOGY',N'Event category',N'OPTION',1,80,10),
(N'CHRONOLOGY_DATE',N'CHRONOLOGY',N'Event date',N'DATE',0,30,20),
(N'CHRONOLOGY_ACTORS',N'CHRONOLOGY',N'Participants',N'TEXT',0,500,30),
(N'CHRONOLOGY_ACCOUNT',N'CHRONOLOGY',N'Event account, date uncertainty and contrary accounts',N'MULTILINE',1,4000,40)
) v(FieldCode,SectionCode,Name,DataType,IsRequired,MaxLength,SortOrder)
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_RPField f WHERE f.FieldCode=v.FieldCode);

INSERT POLOXI.Legal_RPOption(FieldCode,Code,Name,SortOrder)
SELECT v.FieldCode,v.Code,v.Name,ROW_NUMBER() OVER(PARTITION BY v.FieldCode ORDER BY v.Name)*10 FROM (VALUES
(N'OWNERSHIP_FORM',N'SOLE',N'Sole ownership'),(N'OWNERSHIP_FORM',N'COMMON',N'Tenancy in common'),(N'OWNERSHIP_FORM',N'JOINT',N'Joint tenancy'),(N'OWNERSHIP_FORM',N'ENTIRETY',N'Tenancy by entirety (where recognized)'),(N'OWNERSHIP_FORM',N'COMMUNITY',N'Community property (where recognized)'),(N'OWNERSHIP_FORM',N'TRUST',N'Trust-held interest'),(N'OWNERSHIP_FORM',N'ENTITY',N'Entity-held interest'),(N'OWNERSHIP_FORM',N'LEASEHOLD',N'Leasehold'),(N'OWNERSHIP_FORM',N'DISPUTED',N'Disputed / undetermined'),
(N'LEASE_KIND',N'RESIDENTIAL',N'Residential lease'),(N'LEASE_KIND',N'COMMERCIAL',N'Commercial lease'),(N'LEASE_KIND',N'PERIODIC',N'Periodic tenancy'),(N'LEASE_KIND',N'SUBLEASE',N'Sublease'),(N'LEASE_KIND',N'LICENSE',N'License / occupancy agreement'),(N'LEASE_KIND',N'ORAL',N'Alleged oral agreement'),(N'LEASE_KIND',N'DISPUTED',N'Disputed agreement'),
(N'RENT_FREQUENCY',N'MONTHLY',N'Monthly'),(N'RENT_FREQUENCY',N'WEEKLY',N'Weekly'),(N'RENT_FREQUENCY',N'QUARTERLY',N'Quarterly'),(N'RENT_FREQUENCY',N'ANNUAL',N'Annual'),(N'RENT_FREQUENCY',N'OTHER',N'Other / contractual'),
(N'PARTY_ROLE',N'TRUSTEE',N'Trustee'),(N'PARTY_ROLE',N'ASSOCIATION',N'Owners association'),(N'PARTY_ROLE',N'GUARANTOR',N'Guarantor'),(N'PARTY_ROLE',N'DEVELOPER',N'Developer'),(N'PARTY_ROLE',N'DESIGNER',N'Architect / design professional'),(N'PARTY_ROLE',N'SUBCONTRACTOR',N'Subcontractor'),(N'PARTY_ROLE',N'GOVERNMENT',N'Government / public authority'),(N'PARTY_ROLE',N'INSURER',N'Insurer'),
(N'INSTRUMENT',N'DEED_TRUST',N'Deed of trust / mortgage'),(N'INSTRUMENT',N'RELEASE',N'Release / reconveyance'),(N'INSTRUMENT',N'ASSIGNMENT',N'Assignment'),(N'INSTRUMENT',N'JUDGMENT',N'Judgment / court order'),(N'INSTRUMENT',N'LIS_PENDENS',N'Notice of pending action'),(N'INSTRUMENT',N'PLAT',N'Plat / subdivision map'),(N'INSTRUMENT',N'TITLE_COMMITMENT',N'Title commitment / report'),(N'INSTRUMENT',N'PROBATE',N'Probate / succession instrument'),
(N'RIGHT_KIND',N'NECESSITY',N'Claimed easement by necessity'),(N'RIGHT_KIND',N'LICENSE',N'License / permission'),(N'RIGHT_KIND',N'ADVERSE_POSSESSION',N'Claimed adverse possession'),(N'RIGHT_KIND',N'PUBLIC',N'Public right / dedication'),(N'RIGHT_KIND',N'SUPPORT',N'Lateral / subjacent support'),
(N'DEFECT_KIND',N'ENVELOPE',N'Building envelope / roofing'),(N'DEFECT_KIND',N'FIRE',N'Fire / life safety'),(N'DEFECT_KIND',N'DESIGN',N'Design / specification'),(N'DEFECT_KIND',N'MATERIAL',N'Material / product'),(N'DEFECT_KIND',N'ENVIRONMENTAL',N'Environmental / contamination'),(N'DEFECT_KIND',N'WORKMANSHIP',N'Workmanship'),
(N'RELIEF_KIND',N'RESCISSION',N'Rescission'),(N'RELIEF_KIND',N'REFORMATION',N'Reformation'),(N'RELIEF_KIND',N'PARTITION',N'Partition'),(N'RELIEF_KIND',N'CANCELLATION',N'Instrument cancellation'),(N'RELIEF_KIND',N'ACCOUNTING',N'Accounting'),(N'RELIEF_KIND',N'RESTITUTION',N'Restitution'),(N'RELIEF_KIND',N'FEES',N'Fees / costs (subject to authority)'),
(N'CLAIM_DEFENSE',N'LIMITATIONS',N'Limitations / repose'),(N'CLAIM_DEFENSE',N'LACHES',N'Laches'),(N'CLAIM_DEFENSE',N'ESTOPPEL',N'Estoppel / waiver'),(N'CLAIM_DEFENSE',N'PERMISSION',N'Permission / consent'),(N'CLAIM_DEFENSE',N'PAYMENT',N'Payment / cure'),(N'CLAIM_DEFENSE',N'NOTICE',N'Notice / service deficiency'),(N'CLAIM_DEFENSE',N'STANDING',N'Standing / capacity'),(N'CLAIM_DEFENSE',N'PRIORITY',N'Priority / purchaser protection'),(N'CLAIM_DEFENSE',N'CAUSATION',N'Causation / alternative cause'),(N'CLAIM_DEFENSE',N'PRECLUSION',N'Preclusion / prior adjudication'),(N'CLAIM_DEFENSE',N'JURISDICTION',N'Jurisdiction / venue'),(N'CLAIM_DEFENSE',N'OTHER',N'Other asserted defense'),
(N'LOSS_KIND',N'FEES',N'Claimed fees / costs'),(N'LOSS_KIND',N'RELOCATION',N'Relocation / temporary accommodation'),(N'LOSS_KIND',N'INTEREST',N'Claimed interest'),(N'LOSS_KIND',N'RESTORATION',N'Restoration / remediation'),(N'LOSS_KIND',N'ASSESSMENT',N'Association assessments'),
(N'DEADLINE_KIND',N'LIMITATIONS',N'Potential limitation period'),(N'DEADLINE_KIND',N'REPOSE',N'Potential repose period'),(N'DEADLINE_KIND',N'NOTICE',N'Notice / cure date'),(N'DEADLINE_KIND',N'RESPONSE',N'Pleading / response date'),(N'DEADLINE_KIND',N'DISCOVERY',N'Discovery date'),(N'DEADLINE_KIND',N'HEARING',N'Hearing / trial date'),(N'DEADLINE_KIND',N'SALE',N'Sale / foreclosure date'),(N'DEADLINE_KIND',N'PERFORMANCE',N'Contractual performance date'),(N'DEADLINE_KIND',N'APPEAL',N'Potential appeal date'),
(N'FINANCE_KIND',N'MORTGAGE',N'Mortgage / deed of trust'),(N'FINANCE_KIND',N'MECHANIC',N'Mechanic / construction lien'),(N'FINANCE_KIND',N'TAX',N'Tax lien'),(N'FINANCE_KIND',N'JUDGMENT',N'Judgment lien'),(N'FINANCE_KIND',N'ASSOCIATION',N'Association lien'),(N'FINANCE_KIND',N'OTHER',N'Other claimed security interest'),
(N'LAND_USE_KIND',N'ZONING',N'Zoning / permitted use'),(N'LAND_USE_KIND',N'PERMIT',N'Building / occupancy permit'),(N'LAND_USE_KIND',N'COVENANT',N'Covenant / deed restriction'),(N'LAND_USE_KIND',N'ASSOCIATION',N'Association rule / declaration'),(N'LAND_USE_KIND',N'ENVIRONMENT',N'Environmental restriction'),(N'LAND_USE_KIND',N'GOVERNMENT',N'Government order / enforcement'),
(N'EXPERT_DISCIPLINE',N'SURVEY',N'Land surveying'),(N'EXPERT_DISCIPLINE',N'ENGINEERING',N'Engineering'),(N'EXPERT_DISCIPLINE',N'ARCHITECTURE',N'Architecture'),(N'EXPERT_DISCIPLINE',N'APPRAISAL',N'Appraisal / valuation'),(N'EXPERT_DISCIPLINE',N'INSPECTION',N'Building inspection'),(N'EXPERT_DISCIPLINE',N'ENVIRONMENT',N'Environmental assessment'),(N'EXPERT_DISCIPLINE',N'ACCOUNTING',N'Forensic accounting'),(N'EXPERT_DISCIPLINE',N'OTHER',N'Other discipline'),
(N'DISCOVERY_KIND',N'RECORDS',N'Records request'),(N'DISCOVERY_KIND',N'PRODUCTION',N'Document production'),(N'DISCOVERY_KIND',N'INTERROGATORY',N'Interrogatory'),(N'DISCOVERY_KIND',N'ADMISSION',N'Request for admission'),(N'DISCOVERY_KIND',N'DEPOSITION',N'Deposition'),(N'DISCOVERY_KIND',N'INSPECTION',N'Site inspection'),(N'DISCOVERY_KIND',N'SUBPOENA',N'Subpoena'),(N'DISCOVERY_KIND',N'PRESERVATION',N'Preservation request'),
(N'RESOLUTION_KIND',N'DEMAND',N'Demand / proposal'),(N'RESOLUTION_KIND',N'MEDIATION',N'Mediation'),(N'RESOLUTION_KIND',N'AGREEMENT',N'Settlement agreement'),(N'RESOLUTION_KIND',N'STIPULATION',N'Stipulation / consent order'),(N'RESOLUTION_KIND',N'JUDGMENT',N'Judgment implementation'),(N'RESOLUTION_KIND',N'PERFORMANCE',N'Performance / enforcement'),
(N'CHRONOLOGY_KIND',N'ACQUISITION',N'Acquisition / transfer'),(N'CHRONOLOGY_KIND',N'RECORDING',N'Recording'),(N'CHRONOLOGY_KIND',N'OCCUPANCY',N'Possession / occupancy'),(N'CHRONOLOGY_KIND',N'PAYMENT',N'Payment / default'),(N'CHRONOLOGY_KIND',N'NOTICE',N'Notice / service'),(N'CHRONOLOGY_KIND',N'WORK',N'Construction / repair'),(N'CHRONOLOGY_KIND',N'DISCOVERY',N'Condition discovery / inspection'),(N'CHRONOLOGY_KIND',N'INTERFERENCE',N'Access interference / objection'),(N'CHRONOLOGY_KIND',N'PROCEDURAL',N'Filing / hearing / order'),(N'CHRONOLOGY_KIND',N'RESOLUTION',N'Negotiation / resolution'),(N'CHRONOLOGY_KIND',N'OTHER',N'Other event')
) v(FieldCode,Code,Name)
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_RPOption o WHERE o.FieldCode=v.FieldCode AND o.Code=v.Code AND o.TenantId IS NULL AND o.IsDeleted=0);

INSERT POLOXI.Legal_RPOption(FieldCode,Code,Name,SortOrder)
SELECT f.FieldCode,o.Code,o.Name,o.SortOrder FROM POLOXI.Legal_RPField f
CROSS JOIN POLOXI.Legal_RPOption o
WHERE f.FieldCode IN(N'LEASE_CURRENCY',N'FINANCE_CURRENCY') AND o.FieldCode=N'CURRENCY' AND o.TenantId IS NULL AND o.IsDeleted=0
AND NOT EXISTS(SELECT 1 FROM POLOXI.Legal_RPOption x WHERE x.FieldCode=f.FieldCode AND x.Code=o.Code AND x.TenantId IS NULL AND x.IsDeleted=0);

INSERT POLOXI.Legal_DecisionDomainPackDimension(DecisionDomainPackId,DimensionCode,Name,Description,SortOrder)
SELECT @Pack,s.SectionCode,s.Name,s.Description,s.SortOrder FROM POLOXI.Legal_RPSection s WHERE s.TenantId IS NULL AND s.IsDeleted=0
AND NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainPackDimension d WHERE d.DecisionDomainPackId=@Pack AND d.DimensionCode=s.SectionCode AND d.TenantId IS NULL AND d.IsDeleted=0);

DECLARE @Evidence TABLE(Code NVARCHAR(60),Name NVARCHAR(200),Dimension NVARCHAR(60),Description NVARCHAR(1000),Subtype NVARCHAR(120));
INSERT @Evidence VALUES
(N'TITLE_SEARCH',N'Title search / commitment',N'TITLE',N'Search scope, exceptions and chain gaps; not an adjudication of ownership.',NULL),
(N'TRANSFER_INSTRUMENT',N'Deed / transfer instrument',N'TITLE',N'Execution, delivery, recording and authenticity of transfer instrument.',NULL),
(N'LOAN_SECURITY',N'Loan / security / assignment',N'FINANCING',N'Original obligations, security, assignment and claimed balance.',NULL),
(N'LIEN_SALE_RECORD',N'Lien / foreclosure / sale record',N'FINANCING',N'Lien creation, notice, payoff, priority and sale documents.',NULL),
(N'LAND_USE_RECORD',N'Permit / restriction / association record',N'LAND_USE',N'Issuing authority, applicable parcels and effective version.',NULL),
(N'INSPECTION_EXPERT',N'Inspection / expert opinion',N'EXPERT',N'Qualifications, methods, precise findings and limitations.',NULL),
(N'PROPERTY_PHOTO',N'Property photograph / video',N'PROPERTY',N'Location, date, creator and depicted condition; avoid inferred causation.',NULL),
(N'WITNESS_ACCOUNT',N'Witness statement / testimony',N'CHRONOLOGY',N'Personal knowledge, dates, exact testimony and contrary accounts.',NULL),
(N'DISCOVERY_RESPONSE',N'Discovery request / response',N'DISCOVERY',N'Distinguish requests and allegations from responses and authenticated exhibits.',NULL),
(N'RESOLUTION_DOCUMENT',N'Proposal / settlement / release',N'RESOLUTION',N'Distinguish proposed terms from acceptance, authority and performance.',NULL),
(N'RENT_LEDGER',N'Rent / deposit / payment ledger',N'FINANCIAL',N'Period, credits, charges, receipts and disputed balances.',N'LANDLORD_TENANT'),
(N'HABITABILITY_RECORD',N'Condition complaint / repair response',N'LEASE',N'Condition, notice, inspection, repair and disputed response records.',N'LANDLORD_TENANT'),
(N'BOUNDARY_MAP',N'Survey / plat / boundary map',N'BOUNDARY',N'Datum, monuments, parcel identity, qualifications and conflicts.',N'BOUNDARY_EASEMENT'),
(N'ACCESS_HISTORY',N'Access / permission / obstruction record',N'BOUNDARY',N'Duration, permission, scope, interruptions and contrary accounts.',N'BOUNDARY_EASEMENT'),
(N'CONSTRUCTION_CONTRACT',N'Construction contract / warranty',N'DEFECT',N'Parties, scope, amendments, warranties and allocation provisions.',N'CONSTRUCTION_DEFECT'),
(N'CONSTRUCTION_TEST',N'Testing / completion / repair record',N'DEFECT',N'Inspection methods, test results, dates, alternative causes and repair costs.',N'CONSTRUCTION_DEFECT'),
(N'APPLICABLE_AUTHORITY',N'Statute / regulation / judicial authority',N'CLAIM',N'Authoritative text, jurisdiction, effective date, treatment and issue-specific applicability.',NULL),
(N'COURT_ORDER',N'Pleading / court order / docket',N'DEADLINE',N'Distinguish allegations from findings and identify procedural standard and operative dates.',NULL);
INSERT @Evidence
SELECT e.EvidenceTypeCode,e.Name,e.DimensionCode,e.Description,v.Subtype
FROM (VALUES (N'LEASE_AGREEMENT',N'LANDLORD_TENANT'),(N'SURVEY_ACCESS',N'BOUNDARY_EASEMENT'),(N'DEFECT_REPORT',N'CONSTRUCTION_DEFECT')) v(Code,Subtype)
JOIN POLOXI.Legal_DecisionDomainPackEvidenceType e ON e.DecisionDomainPackId=@Pack AND e.EvidenceTypeCode=v.Code AND e.TenantId IS NULL AND e.IsDeleted=0;
INSERT POLOXI.Legal_DecisionDomainPackEvidenceType(DecisionDomainPackId,EvidenceTypeCode,Name,DimensionCode,Description,SortOrder)
SELECT @Pack,e.Code,e.Name,e.Dimension,e.Description,200+ROW_NUMBER() OVER(ORDER BY e.Code)*10 FROM @Evidence e
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainPackEvidenceType x WHERE x.DecisionDomainPackId=@Pack AND x.EvidenceTypeCode=e.Code AND x.TenantId IS NULL AND x.IsDeleted=0);
INSERT POLOXI.Legal_DecisionDomainPackEvidenceTypeMatterType(DecisionDomainPackEvidenceTypeId,MatterSubtypeId,TenantId)
SELECT t.DecisionDomainPackEvidenceTypeId,s.MatterSubtypeId,NULL FROM @Evidence e
JOIN POLOXI.Legal_DecisionDomainPackEvidenceType t ON t.DecisionDomainPackId=@Pack AND t.EvidenceTypeCode=e.Code AND t.TenantId IS NULL AND t.IsDeleted=0
JOIN POLOXI.Legal_MatterSubtype s ON s.Code=e.Subtype AND s.TenantId IS NULL AND s.IsActive=1 AND s.IsDeleted=0
JOIN POLOXI.Legal_MatterType m ON m.MatterTypeId=s.MatterTypeId AND m.Code=N'REAL_PROPERTY' AND m.IsDeleted=0
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainPackEvidenceTypeMatterType x WHERE x.DecisionDomainPackEvidenceTypeId=t.DecisionDomainPackEvidenceTypeId AND x.MatterSubtypeId=s.MatterSubtypeId);

INSERT POLOXI.Legal_DecisionDomainPackVerificationProfile(DecisionDomainPackId,ProfileCode,Name,Description,SortOrder)
SELECT @Pack,N'RP_'+s.SectionCode,s.Name+N' verification',N'Verify source identity, version, exact passage and proposition support separately. Evaluate scope, dates, contradictory evidence and jurisdiction-specific applicability. Supplied entries and document labels are not verified facts.',s.SortOrder
FROM POLOXI.Legal_RPSection s WHERE s.TenantId IS NULL AND s.IsDeleted=0
AND NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainPackVerificationProfile p WHERE p.DecisionDomainPackId=@Pack AND p.ProfileCode=N'RP_'+s.SectionCode AND p.TenantId IS NULL AND p.IsDeleted=0);

DECLARE @Concept TABLE(Code NVARCHAR(80),Dimension NVARCHAR(60),Name NVARCHAR(200),Description NVARCHAR(1200),Kind NVARCHAR(40),SourceClass NVARCHAR(40),Subtype NVARCHAR(120));
INSERT @Concept VALUES
(N'RP_PARCEL_IDENTITY',N'PROPERTY',N'Parcel identity and disputed extent',N'Identify the same parcel, unit and legal description across sources; address similarity does not establish identity.',N'FACTUAL',N'MATTER_DOCUMENT',NULL),
(N'RP_PARTY_CAPACITY',N'PARTIES',N'Party identity, standing and capacity',N'Separate asserted capacity from instruments or testimony supporting it; identify absent interested parties and disputed authority.',N'MIXED',N'MATTER_DOCUMENT',NULL),
(N'RP_GOVERNING_RULE',N'CLAIM',N'Applicable authority and temporal scope',N'Retrieve actual governing text and controlling treatment for the identified issue, forum and relevant date; do not supply universal property rules.',N'LEGAL_RULE',N'LEGAL_AUTHORITY',NULL),
(N'RP_PROCEDURAL_STANDARD',N'CLAIM',N'Procedural standard and burden',N'Identify the precise issue, movant, burden and standard from applicable sources before comparing requested dispositions.',N'LEGAL_RULE',N'LEGAL_AUTHORITY',NULL),
(N'RP_REMEDY_SCOPE',N'CLAIM',N'Remedy prerequisites and limitations',N'Separate entitlement from remedy scope, equitable conditions and implementation; verify the governing prerequisites.',N'MIXED',N'MATTER_DOCUMENT',NULL),
(N'RP_LIMITATION_ACCRUAL',N'DEADLINE',N'Accrual, limitations, repose and tolling',N'Identify verified governing rules and sourced trigger dates, exceptions and disputed accrual. Never infer a fixed deadline from a category.',N'MIXED',N'LEGAL_AUTHORITY',NULL),
(N'RP_LOSS_QUANTUM',N'FINANCIAL',N'Loss calculation and offsets',N'Use source-grounded amounts, dates, currencies and methods; distinguish repair cost, diminution, rent and other losses and avoid double recovery.',N'FACTUAL',N'MATTER_DOCUMENT',NULL),
(N'RP_EXPERT_FOUNDATION',N'EXPERT',N'Expert foundation and competing findings',N'Preserve qualifications, methods, assumptions, limitations, contrary findings and source passages; an expert label is not authority.',N'FACTUAL',N'MATTER_DOCUMENT',NULL),
(N'RP_SOURCE_CONTRADICTION',N'DISCOVERY',N'Source authenticity and contradictions',N'Track inconsistent instruments, dates, testimony and maps with exact passages; missing evidence remains unknown, not false.',N'FACTUAL',N'MATTER_DOCUMENT',NULL),
(N'RP_SETTLEMENT_ACCEPTANCE',N'RESOLUTION',N'Acceptance, authority and performance',N'Distinguish offers from authorized acceptance, conditions, release scope and actual performance; do not treat negotiation as concession.',N'MIXED',N'MATTER_DOCUMENT',NULL),
(N'RP_FINANCE_PRIORITY',N'FINANCING',N'Lien, assignment and priority dispute',N'Reconstruct instruments, dates, notice and competing interests; verify priority rules before legal application.',N'MIXED',N'MATTER_DOCUMENT',NULL),
(N'RP_RESTRICTION_SCOPE',N'LAND_USE',N'Restriction scope and enforceability',N'Identify operative instrument or governmental source, applicable land, effective version, exceptions and competing interpretations.',N'MIXED',N'MATTER_DOCUMENT',NULL),
(N'RP_QT_CHAIN',N'TITLE',N'Chain of title and missing links',N'Reconstruct transfers, execution, delivery, recording and gaps using actual instruments. Recordation alone does not decide title.',N'FACTUAL',N'MATTER_DOCUMENT',N'QUIET_TITLE'),
(N'RP_QT_ADVERSE',N'TITLE',N'Competing claimed interests',N'Identify claimant interest and each adverse interest, source, scope, priority and contrary account without presuming claimant ownership.',N'FACTUAL',N'MATTER_DOCUMENT',N'QUIET_TITLE'),
(N'RP_QT_POSSESSION',N'TITLE',N'Possession and adverse-possession allegations',N'Retrieve occupancy, permission, continuity, acts and disputed dates. Duration and legal elements require applicable authority.',N'MIXED',N'MATTER_DOCUMENT',N'QUIET_TITLE'),
(N'RP_QT_INSTRUMENT_VALIDITY',N'TITLE',N'Instrument validity and purchaser defenses',N'Identify authenticity, execution, delivery, fraud, mistake, notice and purchaser assertions; legal effect requires verified governing rules.',N'MIXED',N'MATTER_DOCUMENT',N'QUIET_TITLE'),
(N'RP_QT_JOINDER',N'PARTIES',N'Interested parties and title decree scope',N'Identify affected interests, absent parties, service and requested decree scope; do not assume an order binds nonparties.',N'MIXED',N'MATTER_DOCUMENT',N'QUIET_TITLE'),
(N'RP_LT_AGREEMENT',N'LEASE',N'Agreement, premises and possession terms',N'Identify executed or alleged agreement, parties, amendments, term, premises, rent and possession evidence.',N'FACTUAL',N'MATTER_DOCUMENT',N'LANDLORD_TENANT'),
(N'RP_LT_DEFAULT',N'LEASE',N'Alleged breach, payment and cure',N'Reconcile obligations, actual payments, credits, alleged breaches, dates, cure opportunities and competing accounts.',N'FACTUAL',N'MATTER_DOCUMENT',N'LANDLORD_TENANT'),
(N'RP_LT_NOTICE',N'NOTICE',N'Notice content, delivery and sufficiency',N'Preserve exact notice text, recipient, date, service and objections. Determine sufficiency from verified local rules, not delivery alone.',N'MIXED',N'MATTER_DOCUMENT',N'LANDLORD_TENANT'),
(N'RP_LT_CONDITION',N'LEASE',N'Condition, habitability and repair response',N'Track observed condition, landlord notice, inspection, repair opportunity and alleged retaliation; applicable protections require authority.',N'MIXED',N'MATTER_DOCUMENT',N'LANDLORD_TENANT'),
(N'RP_LT_LOCAL_PROTECTION',N'LEASE',N'Local tenancy restrictions and defenses',N'Retrieve applicable rent, eviction, anti-retaliation and protected-tenancy rules for the actual locality and dates.',N'LEGAL_RULE',N'LEGAL_AUTHORITY',N'LANDLORD_TENANT'),
(N'RP_LT_DEPOSIT',N'FINANCIAL',N'Deposit, deductions and accounting',N'Reconcile deposit, itemized deductions, condition evidence, delivery dates and actual payments under verified applicable requirements.',N'MIXED',N'MATTER_DOCUMENT',N'LANDLORD_TENANT'),
(N'RP_BE_LOCATION',N'BOUNDARY',N'Boundary location and conflicting surveys',N'Compare instruments, monuments, maps, datum and survey methods; a newer survey is not automatically controlling.',N'FACTUAL',N'MATTER_DOCUMENT',N'BOUNDARY_EASEMENT'),
(N'RP_BE_CREATION',N'BOUNDARY',N'Origin and claimed creation of access rights',N'Identify express instrument or claimed implied, necessity, prescriptive or other basis; each theory needs its own verified legal rule.',N'MIXED',N'MATTER_DOCUMENT',N'BOUNDARY_EASEMENT'),
(N'RP_BE_USE',N'BOUNDARY',N'Use, permission and continuity',N'Preserve type, extent, duration, permission, objections and interruptions of actual use; do not infer hostility or entitlement.',N'FACTUAL',N'MATTER_DOCUMENT',N'BOUNDARY_EASEMENT'),
(N'RP_BE_SCOPE',N'BOUNDARY',N'Benefited land, burdened land and scope',N'Distinguish location, width, purpose, users, overburdening and interference from existence of a right.',N'MIXED',N'MATTER_DOCUMENT',N'BOUNDARY_EASEMENT'),
(N'RP_BE_TERMINATION',N'BOUNDARY',N'Termination and competing defenses',N'Identify release, merger, abandonment, relocation, permission and contrary assertions with actual instruments and conduct.',N'MIXED',N'MATTER_DOCUMENT',N'BOUNDARY_EASEMENT'),
(N'RP_CD_OBLIGATION',N'DEFECT',N'Construction obligations and responsible actors',N'Identify contract, warranties, scope, parties and work allocation; do not infer duty from participation alone.',N'MIXED',N'MATTER_DOCUMENT',N'CONSTRUCTION_DEFECT'),
(N'RP_CD_CONDITION',N'DEFECT',N'Observed condition and departure',N'Separate observed defects, allegations, test results and verified specification or standard; identify exact affected components.',N'FACTUAL',N'MATTER_DOCUMENT',N'CONSTRUCTION_DEFECT'),
(N'RP_CD_CAUSATION',N'DEFECT',N'Causation and alternative explanations',N'Compare supported mechanisms, workmanship, design, materials, maintenance and prior conditions; temporal sequence is not causation.',N'FACTUAL',N'MATTER_DOCUMENT',N'CONSTRUCTION_DEFECT'),
(N'RP_CD_DATES',N'DEADLINE',N'Completion, discovery and pre-suit chronology',N'Preserve actual completion, acceptance, discovery, notice and inspection dates; limitation and repose application requires verified authority.',N'FACTUAL',N'MATTER_DOCUMENT',N'CONSTRUCTION_DEFECT'),
(N'RP_CD_REPAIR',N'FINANCIAL',N'Repair necessity, method and reasonable cost',N'Compare repair alternatives, expert foundation, estimates, mitigation, betterment and overlapping damages using actual sources.',N'FACTUAL',N'MATTER_DOCUMENT',N'CONSTRUCTION_DEFECT'),
(N'RP_CD_COVERAGE',N'DEFECT',N'Insurance and contractual risk allocation',N'Identify actual policies, exclusions, reservations, indemnities and applicable dates; allegations do not establish coverage.',N'MIXED',N'MATTER_DOCUMENT',N'CONSTRUCTION_DEFECT');
INSERT POLOXI.Legal_DecisionDomainConcept(DecisionDomainPackId,ConceptCode,DimensionCode,Name,Description,ConceptKindCode,SourceClassCode,VerificationProfileCode,MatterTypeCode,IsRequiredCoverage,IsFallbackEligible,SortOrder)
SELECT @Pack,c.Code,c.Dimension,c.Name,c.Description,c.Kind,c.SourceClass,N'RP_'+c.Dimension,c.Subtype,0,1,200+ROW_NUMBER() OVER(ORDER BY c.Code)*10 FROM @Concept c
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainConcept x WHERE x.DecisionDomainPackId=@Pack AND x.ConceptCode=c.Code AND x.TenantId IS NULL AND x.IsDeleted=0);

-- Advisory decomposition and distinctions, never hard-coded candidate defeat or legal entitlement.
INSERT POLOXI.Legal_DecisionDomainConceptRelation(DecisionDomainPackId,SourceDecisionDomainConceptId,TargetDecisionDomainConceptId,SourceConceptCode,TargetConceptCode,RelationTypeCode,Description,MatterTypeCode,IsHardConstraint,SortOrder)
SELECT @Pack,s.DecisionDomainConceptId,t.DecisionDomainConceptId,v.SourceCode,v.TargetCode,v.Relation,v.Description,v.Subtype,0,ROW_NUMBER() OVER(ORDER BY v.SourceCode,v.TargetCode)*10
FROM (VALUES
(N'RP_QT_CHAIN',N'RP_QT_INSTRUMENT_VALIDITY',N'DISTINCT_FROM',N'Chain sequence and instrument validity are separate questions.',N'QUIET_TITLE'),
(N'RP_QT_ADVERSE',N'RP_QT_JOINDER',N'MAY_ACTIVATE',N'An adverse interest may require party and decree-scope review.',N'QUIET_TITLE'),
(N'RP_LT_DEFAULT',N'RP_LT_NOTICE',N'DISTINCT_FROM',N'Alleged breach does not establish notice sufficiency.',N'LANDLORD_TENANT'),
(N'RP_LT_DEFAULT',N'RP_LT_CONDITION',N'MAY_ACTIVATE',N'Condition and repair evidence may bear on a claimed default or defense.',N'LANDLORD_TENANT'),
(N'RP_BE_CREATION',N'RP_BE_SCOPE',N'DISTINCT_FROM',N'Existence and scope of a claimed right must be evaluated separately.',N'BOUNDARY_EASEMENT'),
(N'RP_BE_CREATION',N'RP_BE_USE',N'MAY_ACTIVATE',N'Use history may inform a pleaded creation theory but is not entitlement.',N'BOUNDARY_EASEMENT'),
(N'RP_CD_CONDITION',N'RP_CD_CAUSATION',N'DISTINCT_FROM',N'Observed condition does not establish who caused it.',N'CONSTRUCTION_DEFECT'),
(N'RP_CD_CAUSATION',N'RP_EXPERT_FOUNDATION',N'MAY_ACTIVATE',N'Expert methods and limitations may inform competing causal accounts.',N'CONSTRUCTION_DEFECT'),
(N'RP_CD_REPAIR',N'RP_LOSS_QUANTUM',N'DECOMPOSES_TO',N'Repair quantum must preserve method, assumptions, credits and overlapping loss.',N'CONSTRUCTION_DEFECT'),
(N'RP_LIMITATION_ACCRUAL',N'RP_GOVERNING_RULE',N'DISTINCT_FROM',N'Trigger dates and governing legal period are separate source-grounded inputs.',NULL),
(N'RP_REMEDY_SCOPE',N'RP_PROCEDURAL_STANDARD',N'DISTINCT_FROM',N'Remedy scope is distinct from the standard for the current procedural decision.',NULL)
) v(SourceCode,TargetCode,Relation,Description,Subtype)
JOIN POLOXI.Legal_DecisionDomainConcept s ON s.DecisionDomainPackId=@Pack AND s.ConceptCode=v.SourceCode AND s.TenantId IS NULL AND s.IsDeleted=0
JOIN POLOXI.Legal_DecisionDomainConcept t ON t.DecisionDomainPackId=@Pack AND t.ConceptCode=v.TargetCode AND t.TenantId IS NULL AND t.IsDeleted=0
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainConceptRelation x WHERE x.DecisionDomainPackId=@Pack AND x.SourceConceptCode=v.SourceCode AND x.TargetConceptCode=v.TargetCode AND x.RelationTypeCode=v.Relation AND x.TenantId IS NULL AND x.IsDeleted=0);

INSERT POLOXI.Legal_DecisionDomainEntityType(DecisionDomainPackId,EntityTypeCode,Name,DimensionCode,Description,SortOrder)
SELECT @Pack,v.Code,v.Name,v.Dimension,N'Extract identity and role from actual sources; role labels do not establish ownership, liability or authority.',ROW_NUMBER() OVER(ORDER BY v.Code)*10
FROM (VALUES (N'PARCEL',N'Parcel / premises',N'PROPERTY'),(N'OWNER',N'Claimed owner',N'PARTIES'),(N'TENANT',N'Tenant / occupant',N'PARTIES'),(N'LANDLORD',N'Landlord',N'PARTIES'),(N'LENDER',N'Lender / lienholder',N'FINANCING'),(N'TRUSTEE',N'Trustee',N'FINANCING'),(N'CONTRACTOR',N'Contractor',N'DEFECT'),(N'DESIGNER',N'Design professional',N'DEFECT'),(N'SURVEYOR',N'Surveyor',N'EXPERT'),(N'APPRAISER',N'Appraiser',N'EXPERT'),(N'ASSOCIATION',N'Owners association',N'LAND_USE'),(N'INSTRUMENT',N'Recorded / contractual instrument',N'TITLE'),(N'WITNESS',N'Witness / declarant',N'CHRONOLOGY')) v(Code,Name,Dimension)
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainEntityType x WHERE x.DecisionDomainPackId=@Pack AND x.EntityTypeCode=v.Code AND x.TenantId IS NULL AND x.IsDeleted=0);
INSERT POLOXI.Legal_DecisionDomainEventType(DecisionDomainPackId,EventTypeCode,Name,DimensionCode,Description,SortOrder)
SELECT @Pack,v.Code,v.Name,v.Dimension,N'Extract actual or alleged date, actors and exact source separately. Preserve disputed dates and avoid inferred legal effect.',ROW_NUMBER() OVER(ORDER BY v.Code)*10
FROM (VALUES (N'TRANSFER',N'Transfer / acquisition',N'TITLE'),(N'RECORDING',N'Instrument recording',N'TITLE'),(N'OCCUPANCY',N'Possession / occupancy',N'LEASE'),(N'PAYMENT',N'Payment / claimed default',N'FINANCIAL'),(N'NOTICE',N'Notice issuance',N'NOTICE'),(N'SERVICE',N'Notice delivery / service',N'NOTICE'),(N'SURVEY',N'Survey / measurement',N'BOUNDARY'),(N'INTERFERENCE',N'Access interference',N'BOUNDARY'),(N'COMPLETION',N'Work completion / acceptance',N'DEFECT'),(N'DISCOVERY',N'Condition discovery',N'DEFECT'),(N'INSPECTION',N'Inspection / testing',N'EXPERT'),(N'REPAIR',N'Repair / mitigation',N'DEFECT'),(N'SALE',N'Sale / foreclosure',N'FINANCING'),(N'ORDER',N'Court order / hearing',N'DEADLINE'),(N'AGREEMENT',N'Agreement / claimed acceptance',N'RESOLUTION')) v(Code,Name,Dimension)
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainEventType x WHERE x.DecisionDomainPackId=@Pack AND x.EventTypeCode=v.Code AND x.TenantId IS NULL AND x.IsDeleted=0);
INSERT POLOXI.Legal_DecisionDomainTerm(DecisionDomainPackId,TermText,CanonicalCode,TermKindCode,Weight)
SELECT @Pack,v.Term,v.Code,v.Kind,1 FROM (VALUES
(N'APN',N'PARCEL',N'ENTITY'),(N'assessor parcel number',N'PARCEL',N'ENTITY'),(N'premises',N'PARCEL',N'ENTITY'),(N'lessee',N'TENANT',N'ENTITY'),(N'lessor',N'LANDLORD',N'ENTITY'),(N'beneficiary',N'LENDER',N'ENTITY'),(N'land surveyor',N'SURVEYOR',N'ENTITY'),(N'notice to quit',N'NOTICE',N'EVENT'),(N'substantial completion',N'COMPLETION',N'EVENT'),(N'right of way',N'BOUNDARY',N'DIMENSION'),(N'chain of title',N'TITLE',N'DIMENSION'),(N'CC&Rs',N'LAND_USE',N'DIMENSION'),(N'water intrusion',N'DEFECT',N'DIMENSION')
) v(Term,Code,Kind)
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainTerm x WHERE x.DecisionDomainPackId=@Pack AND x.TermText=v.Term AND x.CanonicalCode=v.Code AND x.TenantId IS NULL AND x.IsDeleted=0);

IF EXISTS(SELECT 1 FROM POLOXI.Legal_RPField f WHERE f.TenantId IS NULL AND f.IsDeleted=0 AND f.DataType=N'OPTION' AND NOT EXISTS(SELECT 1 FROM POLOXI.Legal_RPOption o WHERE o.FieldCode=f.FieldCode AND o.TenantId IS NULL AND o.IsDeleted=0))
 THROW 51001, 'Every selectable Real Property field must have database-backed options.', 1;
IF (SELECT COUNT(*) FROM POLOXI.Legal_MatterSubtype s JOIN POLOXI.Legal_MatterType m ON m.MatterTypeId=s.MatterTypeId WHERE m.Code=N'REAL_PROPERTY' AND m.IsDeleted=0 AND s.TenantId IS NULL AND s.IsActive=1 AND s.IsDeleted=0 AND s.Code IN(N'QUIET_TITLE',N'LANDLORD_TENANT',N'BOUNDARY_EASEMENT',N'CONSTRUCTION_DEFECT'))<>4
 THROW 51002, 'All four canonical Real Property subtypes must exist.', 1;
COMMIT TRANSACTION;
