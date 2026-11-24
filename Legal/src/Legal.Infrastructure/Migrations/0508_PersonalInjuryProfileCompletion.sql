SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'POLOXI.Legal_DecisionPIMatterProfile',N'U') IS NULL THROW 51026,'PI profile schema is required.',1;
IF COL_LENGTH(N'POLOXI.Legal_DecisionPIMatterProfile',N'SupplementalFactsJson') IS NULL
 ALTER TABLE POLOXI.Legal_DecisionPIMatterProfile ADD SupplementalFactsJson NVARCHAR(MAX) NULL;
IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name=N'CK_PIProfile_SupplementalJson')
 EXEC(N'ALTER TABLE POLOXI.Legal_DecisionPIMatterProfile ADD CONSTRAINT CK_PIProfile_SupplementalJson CHECK(SupplementalFactsJson IS NULL OR (ISJSON(SupplementalFactsJson)=1 AND LEFT(LTRIM(SupplementalFactsJson),1)=N''{''));');
IF OBJECT_ID(N'POLOXI.Legal_PIProfileField',N'U') IS NULL
 CREATE TABLE POLOXI.Legal_PIProfileField(
 FieldCode NVARCHAR(80) NOT NULL PRIMARY KEY,SectionName NVARCHAR(160) NOT NULL,Name NVARCHAR(160) NOT NULL,
 Description NVARCHAR(1000) NOT NULL,MaxLength INT NOT NULL CHECK(MaxLength BETWEEN 1 AND 4000),SortOrder INT NOT NULL,
 TenantId UNIQUEIDENTIFIER NULL,CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),CreatedByUserId UNIQUEIDENTIFIER NULL,
 ModifiedDateUtc DATETIME2 NULL,ModifiedByUserId UNIQUEIDENTIFIER NULL,IsDeleted BIT NOT NULL DEFAULT 0);
DECLARE @Fields TABLE(FieldCode NVARCHAR(80),SectionName NVARCHAR(160),Name NVARCHAR(160),Description NVARCHAR(1000),SortOrder INT);
INSERT @Fields VALUES
(N'INCIDENT_SOURCE',N'Incident & liability',N'Reporting agency, report number and source identity',N'Identify actual incident reports, custodians, versions and missing originals; report existence does not verify its contents.',10),
(N'INCIDENT_ENVIRONMENT',N'Incident & liability',N'Conditions, sequence, measurements and reconstruction',N'Weather, lighting, location, measurements and competing sequences; identify source and uncertainty.',20),
(N'DUTY_RELATIONSHIP',N'Incident & liability',N'Party relationships, control and alleged duty facts',N'Identify ownership, possession, employment, agency and control accounts; legal duty requires applicable authority.',30),
(N'BREACH_ACCOUNTS',N'Incident & liability',N'Alleged conduct, citations and contrary accounts',N'Capture specific actions/omissions and disputed citations; citations alone do not prove civil liability.',40),
(N'NOTICE_FACTS',N'Incident & liability',N'Actual/constructive notice and prior incident accounts',N'Timing, prior complaints, inspections and contrary evidence; no automatic constructive-notice finding.',50),
(N'COMPARATIVE_FAULT',N'Incident & liability',N'Comparative fault, assumption of risk and mitigation accounts',N'Capture each party position and source without assigning unsupported percentages.',60),
(N'LIABILITY_CONFLICTS',N'Incident & liability',N'Conflicting witnesses, physical evidence and missing facts',N'Identify precise disagreements and evidence tasks; do not resolve conflicts by assertion.',70),
(N'CAUSATION_MECHANISM',N'Medical causation & function',N'Injury mechanism and alternative causes',N'Describe alleged mechanism and medically supported or disputed alternative causes.',110),
(N'CAUSATION_CHRONOLOGY',N'Medical causation & function',N'Symptom onset, initial care and progression',N'Record dates, source records and uncertainties; sequence alone does not establish causation.',120),
(N'PRIOR_CONDITIONS',N'Medical causation & function',N'Prior conditions, accidents and baseline function',N'Capture relevant baseline and aggravation accounts without inferring disclosure completeness.',130),
(N'TREATMENT_GAPS',N'Medical causation & function',N'Treatment gaps, compliance and explanations',N'Identify actual gaps, reasons, financial/access barriers and contrary accounts.',140),
(N'OBJECTIVE_FINDINGS',N'Medical causation & function',N'Imaging, tests and clinical findings',N'Identify findings, date, provider and precise source; interpretation requires qualified review.',150),
(N'PROGNOSIS_FUNCTION',N'Medical causation & function',N'Prognosis, restrictions, permanency and recovery accounts',N'Capture provider opinions and disputed limitations; do not automatically establish permanency.',160),
(N'FUTURE_CARE_BASIS',N'Medical causation & function',N'Future care, life-care plans and medical necessity basis',N'Identify recommendations, probability, assumptions and opposing opinions; amounts remain in existing damages records.',170),
(N'FUNCTIONAL_IMPACT',N'Medical causation & function',N'Activities, assistance, pain and quality-of-life accounts',N'Capture concrete before/after functioning and source corroboration.',180),
(N'MEDICAL_CAUSATION_CONFLICTS',N'Medical causation & function',N'Causation opinions and expert disagreements',N'Compare qualified opinions, methodology, alternative causes and missing records.',190),
(N'WAGE_LOSS_BASIS',N'Damages, coverage & recovery',N'Employment, wage-loss periods and supporting records',N'Employer, earnings baseline, missed work, tax/payroll evidence and disputed calculations; do not duplicate amounts.',210),
(N'EARNING_CAPACITY',N'Damages, coverage & recovery',N'Future earning capacity and vocational/economic assumptions',N'Restrictions, employability, assumptions and conflicting experts.',220),
(N'MEDICAL_CHARGE_REVIEW',N'Damages, coverage & recovery',N'Medical charges, payments and reasonableness disputes',N'Reconcile existing bill rows, paid/incurred charges, write-offs and governing treatment; no universal rule assumed.',230),
(N'OTHER_LOSS_BASIS',N'Damages, coverage & recovery',N'Property, services, out-of-pocket and derivative loss basis',N'Document loss categories and source support; amounts remain in typed damages records.',240),
(N'COLLATERAL_SOURCES',N'Damages, coverage & recovery',N'Benefits, collateral sources and reimbursement issues',N'Identify benefits and jurisdiction-specific admissibility/offset questions without automatic deductions.',250),
(N'COVERAGE_LAYERS',N'Damages, coverage & recovery',N'Coverage layers, insured identity and reservation disputes',N'Primary/excess, exclusions, priority, reservations and missing policies; policy limits remain in insurance records.',260),
(N'UM_UIM_REVIEW',N'Damages, coverage & recovery',N'UM/UIM, PIP/MedPay and exhaustion/consent issues',N'Identify policy wording, insured status, offsets and notice/consent prerequisites for review.',270),
(N'LIEN_RECONCILIATION',N'Damages, coverage & recovery',N'Lien, benefit and payoff reconciliation',N'Identify custodians, statutory/contractual basis, disputed balances and current payoff sources; retain existing lien amounts.',280),
(N'RECOVERY_ALLOCATION',N'Damages, coverage & recovery',N'Allocation, releases, approvals and net-recovery assumptions',N'Identify multiple claimants, derivative interests, minors/estates and conditions; no settlement acceptance inferred.',290),
(N'PROCEDURAL_CAPACITY',N'Procedure & evidence',N'Claimant capacity, representatives and necessary parties',N'Minority, guardianship, estate, representative authority and joinder sources.',310),
(N'PROCEDURAL_FORUM',N'Procedure & evidence',N'Forum, venue, jurisdiction and related proceedings',N'Court/docket, parties, related proceedings, arbitration, stays and objections.',320),
(N'ACCRUAL_NOTICE_REVIEW',N'Procedure & evidence',N'Accrual, tolling, repose and pre-suit/government notices',N'Identify source dates, applicable authority and unresolved computation; do not calculate or verify deadlines here.',330),
(N'EXPERT_DISCOVERY',N'Procedure & evidence',N'Experts, qualifications, discovery and preservation',N'Identify retained/proposed experts, methods, missing records, production and preservation issues.',340),
(N'EVIDENCE_AUTHENTICITY',N'Procedure & evidence',N'Originals, custody, authenticity and conflicting sources',N'Identify original/copy/version, custodians and evidence gaps; saved notes never verify source evidence.',350),
(N'SETTLEMENT_CONDITIONS',N'Procedure & evidence',N'Demand conditions, acceptance disputes and approval requirements',N'Capture timing, recipients, release terms and actual acceptance/approval evidence.',360),
(N'VEHICLE_DYNAMICS',N'Vehicle, trucking & transport',N'Collision dynamics, road users and traffic-control accounts',N'Impact, speed, paths, signals, visibility, protective equipment and competing reconstruction evidence.',410),
(N'VEHICLE_DATA',N'Vehicle, trucking & transport',N'Electronic data, inspections and vehicle condition',N'EDR/telematics, cameras, maintenance, defects and source custody.',420),
(N'TRUCKING_CONTROL',N'Vehicle, trucking & transport',N'Carrier control, qualifications, hours and load accounts',N'Carrier/driver relationships, dispatch, logs, qualifications, loading and applicable regulatory questions.',430),
(N'RIDESHARE_STATUS',N'Vehicle, trucking & transport',N'Rideshare trip phase and insurance/control accounts',N'App status, passenger/trip records, provider identity and disputed coverage phase.',440),
(N'TRANSPORT_SPECIAL_REGIME',N'Vehicle, trucking & transport',N'Aviation/maritime location, operator and governing-regime facts',N'Vessel/aircraft, status, route, work, location and jurisdiction; no governing regime automatically selected.',450),
(N'PREMISES_HAZARD',N'Premises, animals & security',N'Hazard, control, inspections and opportunity-to-remedy accounts',N'Precise condition, duration, owner/occupier, inspections and contrary evidence.',510),
(N'PREMISES_ENTRY_STATUS',N'Premises, animals & security',N'Entry purpose, permission and warning accounts',N'Occupancy/entry, warning visibility, user knowledge and jurisdiction-specific legal questions.',520),
(N'SECURITY_FORESEEABILITY',N'Premises, animals & security',N'Prior crime, security measures and third-party conduct',N'Prior reports, control, measures, third-party acts and causal disputes; foreseeability is not presumed.',530),
(N'ANIMAL_CONTROL',N'Premises, animals & security',N'Animal identity, owner/control and prior behavior accounts',N'Ownership, custody, location, provocation, restraint and prior knowledge; legal standard requires review.',540),
(N'ALCOHOL_SERVICE',N'Premises, animals & security',N'Alcohol service, intoxication indicators and recipient status',N'Provider identity, timing, recipient age/status and source facts; no dram-shop entitlement assumed.',550),
(N'PRODUCT_IDENTITY',N'Products, exposure & mass tort',N'Product, manufacturer, model, lot and distribution chain',N'Identify actual product/use and custody; do not infer defendant responsibility from product name.',610),
(N'PRODUCT_DEFECT_ACCOUNT',N'Products, exposure & mass tort',N'Design/manufacture/warning allegations and alternatives',N'Instructions, warnings, design, testing, modifications and misuse accounts.',620),
(N'EXPOSURE_HISTORY',N'Products, exposure & mass tort',N'Agent, dose, duration, routes and alternative exposures',N'Work/environment/use history, measurements, dates and source uncertainty.',630),
(N'EXPOSURE_CAUSATION',N'Products, exposure & mass tort',N'General/specific causation opinions and methodology',N'Qualified opinions, latency, differential causes and disputed scientific basis.',640),
(N'MASS_TORT_COORDINATION',N'Products, exposure & mass tort',N'Coordinated actions, product identification and claimant-specific facts',N'MDL/class/mass coordination and individual exposure/injury evidence; shared allegations do not prove individual causation.',650),
(N'MEDICAL_STANDARD_ACCOUNT',N'Medical, care facilities & workplace',N'Provider, procedure, consent and alleged standard-of-care departure',N'Identify care chronology, qualified opinions, alternatives and source records.',710),
(N'MEDICAL_CAUSAL_LINK',N'Medical, care facilities & workplace',N'Alleged departure-to-injury link and outcome alternatives',N'Compare actual course, alternative treatment/outcomes and qualified causation opinions.',720),
(N'FACILITY_CARE',N'Medical, care facilities & workplace',N'Facility duties, staffing, care plan and abuse/neglect accounts',N'Admission, assessments, care plans, staffing, reporting and conflicting records.',730),
(N'WORKPLACE_CONTROL',N'Medical, care facilities & workplace',N'Employer/contractor control, site safety and injury mechanism',N'Employment, contracts, site roles, safety measures and equipment accounts.',740),
(N'WORKPLACE_EXCLUSIVITY',N'Medical, care facilities & workplace',N'Compensation, third-party and exclusivity questions',N'Benefit proceedings, party status and governing exceptions require authority review.',750),
(N'FATAL_INJURY_CAPACITY',N'Fatal & catastrophic injury',N'Decedent, death cause, beneficiaries and estate authority',N'Death records, relationship, dependency and representative capacity; no beneficiary entitlement presumed.',810),
(N'SURVIVAL_DERIVATIVE_CLAIMS',N'Fatal & catastrophic injury',N'Survival, wrongful-death and derivative claim distinctions',N'Claim-specific parties, loss categories and applicable authority; prevent duplicate recovery.',820),
(N'CATASTROPHIC_BASELINE',N'Fatal & catastrophic injury',N'Brain/spinal injury testing, baseline and ongoing assistance',N'Neuropsychological, imaging, neurological and functional evidence; distinguish reported from qualified findings.',830),
(N'LONG_TERM_SUPPORT',N'Fatal & catastrophic injury',N'Caregiver, accommodation and long-term support assumptions',N'Equipment, home adaptation, assistance, life expectancy and conflicting expert assumptions.',840);
INSERT POLOXI.Legal_PIProfileField(FieldCode,SectionName,Name,Description,MaxLength,SortOrder)
SELECT f.FieldCode,f.SectionName,f.Name,f.Description,4000,f.SortOrder FROM @Fields f
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_PIProfileField x WHERE x.FieldCode=f.FieldCode);
COMMIT TRANSACTION;
