SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'POLOXI.Legal_RPField',N'U') IS NULL THROW 51021,'Real Property profile schema is required.',1;
-- Factual capture only: no jurisdiction-specific rule, exemption or legal finding is pre-established.
DECLARE @Sections TABLE(SectionCode NVARCHAR(60),Name NVARCHAR(160),Description NVARCHAR(600),SubtypeCode NVARCHAR(120),SortOrder INT);
INSERT @Sections VALUES
(N'TITLE_CLAIM',N'Title claim & possession elements',N'Claimed title basis, competing estates, possession and element-specific accounts. Required periods and legal consequences must be supported by applicable authority.',N'QUIET_TITLE',170),
(N'TENANCY_PROTECTION',N'Tenancy protections & applicability',N'Building, owner and occupancy facts relevant to local/state protections, exemptions, assistance and alleged retaliatory or discriminatory conduct. Applicability entries are supplied positions, not legal determinations.',N'LANDLORD_TENANT',180),
(N'RENT_TRANSACTION',N'Rent transactions & reconciliation',N'One charge, receipt, credit or adjustment per record. Keep claimed amounts, allocation and conflicting accounts distinct; totals do not establish legally demandable rent.',N'LANDLORD_TENANT',190),
(N'PROJECT',N'Construction project & responsibility',N'Project participants, contracts, work scope, completion events and pre-suit response facts. Contractual responsibility and procedural compliance remain disputed unless independently established.',N'CONSTRUCTION_DEFECT',200),
(N'PROCEDURE',N'Proceedings, orders & procedural review',N'Case identifiers, parties, filings, service, hearing dates, operative orders and jurisdictional objections. Dates are entered from sources, never automatically calculated.',NULL,210),
(N'EVIDENCE_REVIEW',N'Source review & conflicting accounts',N'Review observations, custodians, authentication gaps and precise conflicting accounts. A saved review entry does not promote passages or evidence through verification gates.',NULL,220);
INSERT POLOXI.Legal_RPSection(SectionCode,Name,Description,SubtypeCode,SortOrder)
SELECT s.* FROM @Sections s WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_RPSection x WHERE x.SectionCode=s.SectionCode);
DECLARE @Fields TABLE(FieldCode NVARCHAR(80),SectionCode NVARCHAR(60),Name NVARCHAR(160),DataType NVARCHAR(20),IsRequired BIT,MaxLength INT,SortOrder INT);
INSERT @Fields VALUES
(N'PROPERTY_CITY',N'PROPERTY',N'Property city / municipality',N'TEXT',0,160,110),
(N'PROPERTY_COUNTRY',N'PROPERTY',N'Country / territory',N'TEXT',0,160,120),
(N'PROPERTY_YEAR_BUILT',N'PROPERTY',N'Construction / certificate dates and source',N'MULTILINE',0,2000,130),
(N'PROPERTY_UNIT_COUNT',N'PROPERTY',N'Unit count, buildings and source',N'TEXT',0,200,140),
(N'PROPERTY_CURRENT_OCCUPANCY',N'PROPERTY',N'Current occupants, use and disputed possession',N'MULTILINE',0,4000,150),
(N'PROPERTY_LOCATION_SOURCE',N'PROPERTY',N'Parcel, municipal boundary and address source',N'MULTILINE',0,2000,160),
(N'PARTY_ENTITY',N'PARTIES',N'Entity / trust identity and registration source',N'MULTILINE',0,2000,70),
(N'PARTY_SHARE',N'PARTIES',N'Claimed ownership share or estate',N'TEXT',0,200,80),
(N'PARTY_REPRESENTATION',N'PARTIES',N'Counsel, authorized representative and notice contact',N'MULTILINE',0,2000,90),
(N'PARTY_JOINDER',N'PARTIES',N'Known / unknown interested parties and joinder status',N'MULTILINE',0,4000,100),
(N'TITLE_RECORDER',N'TITLE',N'Recorder, county, book/page and source archive',N'TEXT',0,500,110),
(N'TITLE_CHAIN',N'TITLE',N'Predecessor/successor instruments and chain gaps',N'MULTILINE',0,4000,120),
(N'TITLE_AUTHENTICITY',N'TITLE',N'Signature, delivery, acknowledgement and authenticity disputes',N'MULTILINE',0,4000,130),
(N'TITLE_PRIORITY',N'TITLE',N'Notice, consideration and competing priority accounts',N'MULTILINE',0,4000,140),
(N'TITLE_VESTING',N'TITLE',N'Claimed estate, vesting and interest fraction',N'TEXT',0,500,150),
(N'TITLE_CLAIM_BASIS',N'TITLE_CLAIM',N'Claimed title basis',N'OPTION',1,80,10),
(N'TITLE_AS_OF_DATE',N'TITLE_CLAIM',N'Date as of which title is requested',N'DATE',0,30,20),
(N'TITLE_CLAIMANT',N'TITLE_CLAIM',N'Claimant and precise estate sought',N'MULTILINE',0,2000,30),
(N'TITLE_ADVERSE_CLAIMS',N'TITLE_CLAIM',N'Adverse claimants, instruments and claimed estates',N'MULTILINE',0,4000,40),
(N'TITLE_ACTUAL_POSSESSION',N'TITLE_CLAIM',N'Actual occupation, acts of possession and witnesses',N'MULTILINE',0,4000,50),
(N'TITLE_OPEN_NOTORIOUS',N'TITLE_CLAIM',N'Visible use and claimed notice to owner',N'MULTILINE',0,4000,60),
(N'TITLE_EXCLUSIVE',N'TITLE_CLAIM',N'Exclusive use, shared use and interruptions',N'MULTILINE',0,4000,70),
(N'TITLE_HOSTILE',N'TITLE_CLAIM',N'Claim of right, consent, permission and repudiation accounts',N'MULTILINE',0,4000,80),
(N'TITLE_CONTINUITY',N'TITLE_CLAIM',N'Possession periods, gaps, predecessor use and tacking basis',N'MULTILINE',0,4000,90),
(N'TITLE_TAX_PAYMENTS',N'TITLE_CLAIM',N'Tax assessments, payment history and receipts',N'MULTILINE',0,4000,100),
(N'TITLE_RULE_REVIEW',N'TITLE_CLAIM',N'Jurisdiction-specific elements, periods, exceptions and authority',N'MULTILINE',0,4000,110),
(N'TITLE_CLAIM_OBJECTIONS',N'TITLE_CLAIM',N'Contrary facts, equitable defenses and procedural prerequisites',N'MULTILINE',0,4000,120),
(N'LEASE_EXECUTION',N'LEASE',N'Execution, amendments, signatures and disputed terms',N'MULTILINE',0,4000,140),
(N'RENT_DUE_TERMS',N'LEASE',N'Due date, grace terms and payment instructions',N'MULTILINE',0,2000,150),
(N'LEASE_PAYMENT_ALLOCATION',N'LEASE',N'Payment allocation, credits, fees and disputed ledger terms',N'MULTILINE',0,4000,160),
(N'LEASE_RENEWAL',N'LEASE',N'Renewal, holdover, termination and occupancy accounts',N'MULTILINE',0,4000,170),
(N'DEPOSIT_ACCOUNTING',N'LEASE',N'Deposit receipt, custody, deductions and return accounts',N'MULTILINE',0,4000,180),
(N'TENANCY_PROTECTION_KIND',N'TENANCY_PROTECTION',N'Protection / issue category',N'OPTION',1,80,10),
(N'TENANCY_APPLICABILITY',N'TENANCY_PROTECTION',N'Asserted applicability',N'OPTION',0,80,20),
(N'TENANCY_AUTHORITY',N'TENANCY_PROTECTION',N'Statute, ordinance, version and jurisdiction to review',N'MULTILINE',0,4000,30),
(N'TENANCY_PROPERTY_FACTS',N'TENANCY_PROTECTION',N'Construction, certificate, units and occupancy facts',N'MULTILINE',0,4000,40),
(N'TENANCY_OWNER_FACTS',N'TENANCY_PROTECTION',N'Owner identity, entity structure and owner-occupancy facts',N'MULTILINE',0,4000,50),
(N'TENANCY_EXEMPTION',N'TENANCY_PROTECTION',N'Claimed exemption, prerequisites and contrary facts',N'MULTILINE',0,4000,60),
(N'TENANCY_EXEMPTION_NOTICE',N'TENANCY_PROTECTION',N'Exemption notices, recipients, delivery and source',N'MULTILINE',0,4000,70),
(N'TENANCY_REGISTRATION',N'TENANCY_PROTECTION',N'Registration, fees, certificates and compliance accounts',N'MULTILINE',0,4000,80),
(N'TENANCY_OCCUPANCY_DATE',N'TENANCY_PROTECTION',N'Claimed occupancy commencement date',N'DATE',0,30,90),
(N'TENANCY_PROTECTED_CONDUCT',N'TENANCY_PROTECTION',N'Complaints, protected conduct, assistance and accommodations',N'MULTILINE',0,4000,100),
(N'TENANCY_RELOCATION',N'TENANCY_PROTECTION',N'Relocation/assistance duties, offers and payment evidence',N'MULTILINE',0,4000,110),
(N'TENANCY_CONFLICTS',N'TENANCY_PROTECTION',N'Conflicting facts, sources and unresolved applicability questions',N'MULTILINE',0,4000,120),
(N'RENT_TRANSACTION_KIND',N'RENT_TRANSACTION',N'Transaction category',N'OPTION',1,80,10),
(N'RENT_TRANSACTION_DATE',N'RENT_TRANSACTION',N'Charge / payment / adjustment date',N'DATE',0,30,20),
(N'RENT_PERIOD_START',N'RENT_TRANSACTION',N'Rent period start',N'DATE',0,30,30),
(N'RENT_PERIOD_END',N'RENT_TRANSACTION',N'Rent period end',N'DATE',0,30,40),
(N'RENT_TRANSACTION_AMOUNT',N'RENT_TRANSACTION',N'Claimed transaction amount',N'NUMBER',0,40,50),
(N'RENT_TRANSACTION_CURRENCY',N'RENT_TRANSACTION',N'Transaction currency',N'OPTION',0,80,60),
(N'RENT_TRANSACTION_REFERENCE',N'RENT_TRANSACTION',N'Receipt, bank or ledger reference',N'TEXT',0,500,70),
(N'RENT_TRANSACTION_PARTIES',N'RENT_TRANSACTION',N'Payer, payee, recipient and custodian',N'TEXT',0,500,80),
(N'RENT_TRANSACTION_STATUS',N'RENT_TRANSACTION',N'Reconciliation position',N'OPTION',0,80,90),
(N'RENT_TRANSACTION_ACCOUNT',N'RENT_TRANSACTION',N'Allocation, opposing account and reconciliation gaps',N'MULTILINE',1,4000,100),
(N'NOTICE_DEMANDED_AMOUNT',N'NOTICE',N'Amount demanded in notice',N'NUMBER',0,40,100),
(N'NOTICE_AMOUNT_CURRENCY',N'NOTICE',N'Demand currency',N'OPTION',0,80,110),
(N'NOTICE_RENT_PERIOD',N'NOTICE',N'Periods, charges, credits and exclusions demanded',N'MULTILINE',0,4000,120),
(N'NOTICE_DELIVERY_ATTEMPTS',N'NOTICE',N'Personal/substitute/posting/mailing attempts and sequence',N'MULTILINE',0,4000,130),
(N'NOTICE_MAILING',N'NOTICE',N'Mailing date, address, postage and supporting proof',N'MULTILINE',0,4000,140),
(N'NOTICE_PAYMENT_INSTRUCTIONS',N'NOTICE',N'Payee, address, availability and instructions in actual notice',N'MULTILINE',0,4000,150),
(N'NOTICE_PROPOSED_CURE_DATE',N'NOTICE',N'Source-entered proposed cure date (not calculated)',N'DATE',0,30,160),
(N'NOTICE_TIME_COMPUTATION',N'NOTICE',N'Trigger, exclusions, holidays, service additions and disputed computation',N'MULTILINE',0,4000,170),
(N'RIGHT_USE_START',N'BOUNDARY',N'Claimed use commencement date',N'DATE',0,30,110),
(N'RIGHT_USE_END',N'BOUNDARY',N'Claimed use cessation / interruption date',N'DATE',0,30,120),
(N'RIGHT_MONUMENTS',N'BOUNDARY',N'Monuments, coordinates, plat conflicts and measurement sources',N'MULTILINE',0,4000,130),
(N'RIGHT_SURVEY_METHOD',N'BOUNDARY',N'Survey datum, methods, precision and competing surveys',N'MULTILINE',0,4000,140),
(N'RIGHT_CREATION_ELEMENTS',N'BOUNDARY',N'Claimed creation elements, severance history and supporting facts',N'MULTILINE',0,4000,150),
(N'RIGHT_MAINTENANCE',N'BOUNDARY',N'Maintenance allocation, expenses and overburdening accounts',N'MULTILINE',0,4000,160),
(N'RIGHT_INTERFERENCE',N'BOUNDARY',N'Obstructions, encroachments, alternative access and harm',N'MULTILINE',0,4000,170),
(N'RIGHT_RELOCATION',N'BOUNDARY',N'Relocation proposals, consent, scope and objections',N'MULTILINE',0,4000,180),
(N'PROJECT_ROLE',N'PROJECT',N'Participant / project role',N'OPTION',1,80,10),
(N'PROJECT_PARTICIPANT',N'PROJECT',N'Participant, license and contract identity',N'TEXT',0,500,20),
(N'PROJECT_SCOPE',N'PROJECT',N'Work package, design/specifications and responsibility account',N'MULTILINE',1,4000,30),
(N'PROJECT_CONTRACT_DATE',N'PROJECT',N'Contract / work authorization date',N'DATE',0,30,40),
(N'PROJECT_PERMITS',N'PROJECT',N'Permits, code editions, approved plans and inspection sources',N'MULTILINE',0,4000,50),
(N'PROJECT_COMPLETION_EVENTS',N'PROJECT',N'Substantial completion, acceptance, occupancy and final completion distinctions',N'MULTILINE',0,4000,60),
(N'PROJECT_WARRANTY',N'PROJECT',N'Express/implied warranty account, term and exclusions to review',N'MULTILINE',0,4000,70),
(N'PROJECT_CHANGE_ORDERS',N'PROJECT',N'Changes, substitutions, approvals and allocation disputes',N'MULTILINE',0,4000,80),
(N'PROJECT_PRESUIT',N'PROJECT',N'Applicable pre-suit process, notice, response and authority to review',N'MULTILINE',0,4000,90),
(N'PROJECT_INSPECTION_OFFER',N'PROJECT',N'Inspection/repair offers, access, acceptance and objections',N'MULTILINE',0,4000,100),
(N'PROJECT_INDEMNITY',N'PROJECT',N'Indemnity, additional insured and contribution terms to review',N'MULTILINE',0,4000,110),
(N'DEFECT_FIRST_MANIFESTATION',N'DEFECT',N'First observed manifestation date',N'DATE',0,30,120),
(N'DEFECT_LOCATION',N'DEFECT',N'Location, affected systems, units and extent',N'MULTILINE',0,4000,130),
(N'DEFECT_TESTING',N'DEFECT',N'Testing protocols, sampling, chain of custody and limitations',N'MULTILINE',0,4000,140),
(N'DEFECT_REPAIR_DATE',N'DEFECT',N'Repair / remediation date',N'DATE',0,30,150),
(N'DEFECT_RECURRING',N'DEFECT',N'Recurrence, mitigation, maintenance and changed conditions',N'MULTILINE',0,4000,160),
(N'CLAIM_PARTIES',N'CLAIM',N'Claimant, respondent and claim-specific interests',N'MULTILINE',0,2000,80),
(N'CLAIM_ELEMENTS',N'CLAIM',N'Element-by-element supplied facts, contrary accounts and gaps',N'MULTILINE',0,4000,90),
(N'CLAIM_FEES_AUTHORITY',N'CLAIM',N'Fee/cost/interest basis and authority to verify',N'MULTILINE',0,4000,100),
(N'FINANCIAL_AS_OF_DATE',N'FINANCIAL',N'Balance / loss as-of date',N'DATE',0,30,100),
(N'FINANCIAL_TAX_TREATMENT',N'FINANCIAL',N'Tax, fee, interest and exclusion assumptions',N'MULTILINE',0,2000,110),
(N'FINANCIAL_DISPUTED_AMOUNT',N'FINANCIAL',N'Disputed component amount',N'NUMBER',0,40,120),
(N'FINANCIAL_RECONCILIATION',N'FINANCIAL',N'Source reconciliation, alternative totals and unresolved credits',N'MULTILINE',0,4000,130),
(N'DEADLINE_REVIEW_STATUS',N'DEADLINE',N'Deadline review status (not a verified legal finding)',N'OPTION',0,80,70),
(N'DEADLINE_SOURCE_DATE',N'DEADLINE',N'Authority/source review date',N'DATE',0,30,80),
(N'PROCEDURE_KIND',N'PROCEDURE',N'Proceeding / event category',N'OPTION',1,80,10),
(N'PROCEDURE_COURT',N'PROCEDURE',N'Court / tribunal, division and department',N'TEXT',0,500,20),
(N'PROCEDURE_CASE_NUMBER',N'PROCEDURE',N'Case / docket identifier',N'TEXT',0,200,30),
(N'PROCEDURE_DATE',N'PROCEDURE',N'Filing, hearing, service or order date',N'DATE',0,30,40),
(N'PROCEDURE_PARTIES',N'PROCEDURE',N'Participating parties, service recipients and representation',N'MULTILINE',0,2000,50),
(N'PROCEDURE_DETAILS',N'PROCEDURE',N'Pleading, motion, order, requested relief and operative terms',N'MULTILINE',1,4000,60),
(N'PROCEDURE_SERVICE',N'PROCEDURE',N'Summons/pleading service, attempts, proof and objections',N'MULTILINE',0,4000,70),
(N'PROCEDURE_JURISDICTION',N'PROCEDURE',N'Subject matter, personal jurisdiction, venue and objections',N'MULTILINE',0,4000,80),
(N'PROCEDURE_PRIOR_ACTIONS',N'PROCEDURE',N'Related actions, bankruptcy, stays, preclusion and appeals',N'MULTILINE',0,4000,90),
(N'PROCEDURE_COMPLIANCE',N'PROCEDURE',N'Operative obligations, performance and unresolved review tasks',N'MULTILINE',0,4000,100),
(N'EVIDENCE_REVIEW_KIND',N'EVIDENCE_REVIEW',N'Review category',N'OPTION',1,80,10),
(N'EVIDENCE_REVIEW_DATE',N'EVIDENCE_REVIEW',N'Review / observation date',N'DATE',0,30,20),
(N'EVIDENCE_REVIEWER',N'EVIDENCE_REVIEW',N'Reviewer and source custodian',N'TEXT',0,500,30),
(N'EVIDENCE_SOURCE_IDENTITY',N'EVIDENCE_REVIEW',N'Source identity, original/copy, version and custodian',N'MULTILINE',0,4000,40),
(N'EVIDENCE_REVIEW_STATUS',N'EVIDENCE_REVIEW',N'Review progress (does not verify evidence)',N'OPTION',0,80,50),
(N'EVIDENCE_REVIEW_ACCOUNT',N'EVIDENCE_REVIEW',N'Observed source facts, exact passages and review limitations',N'MULTILINE',1,4000,60),
(N'EVIDENCE_CONTRARY_ACCOUNT',N'EVIDENCE_REVIEW',N'Contrary source/party, precise disagreement and unresolved comparison',N'MULTILINE',0,4000,70),
(N'EVIDENCE_REVIEW_GAPS',N'EVIDENCE_REVIEW',N'Authentication, chain-of-custody, completeness and next evidence tasks',N'MULTILINE',0,4000,80);
INSERT POLOXI.Legal_RPField(FieldCode,SectionCode,Name,DataType,IsRequired,MaxLength,SortOrder)
SELECT f.* FROM @Fields f WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_RPField x WHERE x.FieldCode=f.FieldCode);
DECLARE @Options TABLE(FieldCode NVARCHAR(80),Code NVARCHAR(80),Name NVARCHAR(160));
INSERT @Options VALUES
(N'TITLE_CLAIM_BASIS',N'INSTRUMENT',N'Claimed recorded/unrecorded instrument'),(N'TITLE_CLAIM_BASIS',N'SUCCESSION',N'Claimed succession / trust interest'),(N'TITLE_CLAIM_BASIS',N'ADVERSE_POSSESSION',N'Claimed adverse possession'),(N'TITLE_CLAIM_BASIS',N'REFORMATION',N'Claimed reformation / cancellation basis'),(N'TITLE_CLAIM_BASIS',N'OTHER',N'Other claimed basis'),(N'TITLE_CLAIM_BASIS',N'UNKNOWN',N'Unknown / not yet supplied'),
(N'TENANCY_PROTECTION_KIND',N'RENT_CONTROL',N'Local rent regulation'),(N'TENANCY_PROTECTION_KIND',N'JUST_CAUSE',N'Just-cause / termination protection'),(N'TENANCY_PROTECTION_KIND',N'STATE_PROTECTION',N'State tenancy protection'),(N'TENANCY_PROTECTION_KIND',N'HABITABILITY',N'Habitability / repair obligations'),(N'TENANCY_PROTECTION_KIND',N'RETALIATION',N'Alleged retaliation'),(N'TENANCY_PROTECTION_KIND',N'DISCRIMINATION',N'Alleged discrimination / accommodation'),(N'TENANCY_PROTECTION_KIND',N'RELOCATION',N'Relocation / assistance'),(N'TENANCY_PROTECTION_KIND',N'OTHER',N'Other protection to review'),
(N'TENANCY_APPLICABILITY',N'UNKNOWN',N'Unknown / requires review'),(N'TENANCY_APPLICABILITY',N'CLAIMED_APPLICABLE',N'Party claims applicable'),(N'TENANCY_APPLICABILITY',N'CLAIMED_EXEMPT',N'Party claims exemption'),(N'TENANCY_APPLICABILITY',N'DISPUTED',N'Applicability disputed'),
(N'RENT_TRANSACTION_KIND',N'CHARGE',N'Rent charge'),(N'RENT_TRANSACTION_KIND',N'PAYMENT',N'Claimed payment'),(N'RENT_TRANSACTION_KIND',N'CREDIT',N'Claimed credit'),(N'RENT_TRANSACTION_KIND',N'ADJUSTMENT',N'Adjustment / reversal'),(N'RENT_TRANSACTION_KIND',N'FEE',N'Separately claimed fee'),(N'RENT_TRANSACTION_KIND',N'OTHER',N'Other transaction'),
(N'RENT_TRANSACTION_STATUS',N'UNKNOWN',N'Unknown / not reconciled'),(N'RENT_TRANSACTION_STATUS',N'CLAIMED',N'Party-reported transaction'),(N'RENT_TRANSACTION_STATUS',N'DISPUTED',N'Transaction / allocation disputed'),(N'RENT_TRANSACTION_STATUS',N'RECONCILED_ACCOUNT',N'Reconciled account supplied; authenticity unverified'),
(N'PROJECT_ROLE',N'OWNER',N'Owner / claimant'),(N'PROJECT_ROLE',N'DEVELOPER',N'Developer'),(N'PROJECT_ROLE',N'GENERAL_CONTRACTOR',N'General contractor'),(N'PROJECT_ROLE',N'SUBCONTRACTOR',N'Subcontractor'),(N'PROJECT_ROLE',N'DESIGNER',N'Design professional'),(N'PROJECT_ROLE',N'SUPPLIER',N'Material / product supplier'),(N'PROJECT_ROLE',N'INSPECTOR',N'Inspector'),(N'PROJECT_ROLE',N'OTHER',N'Other participant'),
(N'PROCEDURE_KIND',N'PREFILING',N'Pre-filing review'),(N'PROCEDURE_KIND',N'PLEADING',N'Pleading'),(N'PROCEDURE_KIND',N'SERVICE',N'Service of process'),(N'PROCEDURE_KIND',N'MOTION',N'Motion'),(N'PROCEDURE_KIND',N'HEARING',N'Hearing / trial'),(N'PROCEDURE_KIND',N'ORDER',N'Order / judgment'),(N'PROCEDURE_KIND',N'APPEAL',N'Appeal / review'),(N'PROCEDURE_KIND',N'STAY',N'Stay / bankruptcy'),(N'PROCEDURE_KIND',N'OTHER',N'Other procedural event'),
(N'EVIDENCE_REVIEW_KIND',N'AUTHENTICITY',N'Authenticity / identity review'),(N'EVIDENCE_REVIEW_KIND',N'COMPLETENESS',N'Completeness review'),(N'EVIDENCE_REVIEW_KIND',N'CONFLICT',N'Conflicting accounts'),(N'EVIDENCE_REVIEW_KIND',N'CUSTODY',N'Custody / provenance review'),(N'EVIDENCE_REVIEW_KIND',N'OTHER',N'Other source review');
INSERT @Options
SELECT f.FieldCode,v.Code,v.Name FROM @Fields f CROSS JOIN (VALUES(N'UNKNOWN',N'Unknown / not reviewed'),(N'PENDING',N'Review pending'),(N'IN_PROGRESS',N'Review in progress'),(N'REVIEW_RECORDED',N'Review recorded; not independent verification')) v(Code,Name)
WHERE f.FieldCode IN(N'EVIDENCE_REVIEW_STATUS',N'DEADLINE_REVIEW_STATUS');
-- Reuse DB currency catalog rather than introduce a second hardcoded operational list.
INSERT @Options SELECT f.FieldCode,o.Code,o.Name FROM @Fields f JOIN POLOXI.Legal_RPOption o ON o.FieldCode=N'CURRENCY' AND o.TenantId IS NULL AND o.IsDeleted=0
WHERE f.FieldCode IN(N'RENT_TRANSACTION_CURRENCY',N'NOTICE_AMOUNT_CURRENCY');
INSERT POLOXI.Legal_RPOption(FieldCode,Code,Name,SortOrder)
SELECT o.FieldCode,o.Code,o.Name,ROW_NUMBER() OVER(PARTITION BY o.FieldCode ORDER BY o.Name)*10
FROM @Options o WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_RPOption x WHERE x.FieldCode=o.FieldCode AND x.Code=o.Code AND x.TenantId IS NULL AND x.IsDeleted=0);
IF EXISTS(SELECT 1 FROM @Fields f WHERE f.DataType=N'OPTION' AND NOT EXISTS(SELECT 1 FROM POLOXI.Legal_RPOption o WHERE o.FieldCode=f.FieldCode AND o.IsDeleted=0 AND o.TenantId IS NULL))
 THROW 51022,'Every new selectable field requires DB-backed options.',1;
COMMIT TRANSACTION;

