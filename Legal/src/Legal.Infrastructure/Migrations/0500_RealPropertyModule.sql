SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'POLOXI.Legal_DecisionDomainPack',N'U') IS NULL OR OBJECT_ID(N'POLOXI.Legal_MatterSubtype',N'U') IS NULL
	THROW 51000, 'Real Property requires the existing domain-pack and matter subtype migrations.', 1;

IF OBJECT_ID(N'POLOXI.Legal_RPSection',N'U') IS NULL
BEGIN
CREATE TABLE POLOXI.Legal_RPSection (
 SectionCode NVARCHAR(60) NOT NULL PRIMARY KEY, Name NVARCHAR(160) NOT NULL, Description NVARCHAR(600) NOT NULL, SubtypeCode NVARCHAR(120) NULL, SortOrder INT NOT NULL,
 TenantId UNIQUEIDENTIFIER NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NULL, ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0);
CREATE TABLE POLOXI.Legal_RPField (
 FieldCode NVARCHAR(80) NOT NULL PRIMARY KEY, SectionCode NVARCHAR(60) NOT NULL REFERENCES POLOXI.Legal_RPSection(SectionCode), Name NVARCHAR(160) NOT NULL, DataType NVARCHAR(20) NOT NULL CHECK(DataType IN('TEXT','MULTILINE','DATE','NUMBER','OPTION')), IsRequired BIT NOT NULL DEFAULT 0, MaxLength INT NOT NULL DEFAULT 2000 CHECK(MaxLength BETWEEN 1 AND 4000), SortOrder INT NOT NULL,
 TenantId UNIQUEIDENTIFIER NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NULL, ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0);
CREATE TABLE POLOXI.Legal_RPOption (
 OptionId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(), FieldCode NVARCHAR(80) NOT NULL REFERENCES POLOXI.Legal_RPField(FieldCode), Code NVARCHAR(80) NOT NULL, Name NVARCHAR(160) NOT NULL, SortOrder INT NOT NULL,
 TenantId UNIQUEIDENTIFIER NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NULL, ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0);
CREATE UNIQUE INDEX UX_RPOption_Global ON POLOXI.Legal_RPOption(FieldCode,Code) WHERE TenantId IS NULL AND IsDeleted=0;
CREATE UNIQUE INDEX UX_RPOption_Tenant ON POLOXI.Legal_RPOption(TenantId,FieldCode,Code) WHERE TenantId IS NOT NULL AND IsDeleted=0;
CREATE TABLE POLOXI.Legal_RPProfile (
 ProfileId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(), MatterId UNIQUEIDENTIFIER NOT NULL REFERENCES POLOXI.Legal_DecisionMatter(DecisionMatterId), Summary NVARCHAR(4000) NULL,
 TenantId UNIQUEIDENTIFIER NOT NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NULL, ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0,
 CONSTRAINT UQ_RPProfile_Tenant UNIQUE(TenantId,ProfileId));
CREATE UNIQUE INDEX UX_RPProfile_Matter ON POLOXI.Legal_RPProfile(TenantId,MatterId) WHERE IsDeleted=0;
CREATE TABLE POLOXI.Legal_RPRecord (
 RecordId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(), ProfileId UNIQUEIDENTIFIER NOT NULL, SectionCode NVARCHAR(60) NOT NULL REFERENCES POLOXI.Legal_RPSection(SectionCode), Title NVARCHAR(200) NOT NULL, SourceReference NVARCHAR(1000) NULL,
 TenantId UNIQUEIDENTIFIER NOT NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NULL, ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0,
 CONSTRAINT FK_RPRecord_Profile FOREIGN KEY(TenantId,ProfileId) REFERENCES POLOXI.Legal_RPProfile(TenantId,ProfileId), CONSTRAINT UQ_RPRecord_Tenant UNIQUE(TenantId,RecordId));
CREATE INDEX IX_RPRecord_Profile ON POLOXI.Legal_RPRecord(TenantId,ProfileId,SectionCode) WHERE IsDeleted=0;
CREATE TABLE POLOXI.Legal_RPValue (
 ValueId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(), RecordId UNIQUEIDENTIFIER NOT NULL, FieldCode NVARCHAR(80) NOT NULL REFERENCES POLOXI.Legal_RPField(FieldCode), TextValue NVARCHAR(4000) NULL, DateValue DATE NULL, NumberValue DECIMAL(18,4) NULL,
 TenantId UNIQUEIDENTIFIER NOT NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NULL, ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0,
 CONSTRAINT FK_RPValue_Record FOREIGN KEY(TenantId,RecordId) REFERENCES POLOXI.Legal_RPRecord(TenantId,RecordId),
 CONSTRAINT CK_RPValue_Typed CHECK((CASE WHEN TextValue IS NULL THEN 0 ELSE 1 END + CASE WHEN DateValue IS NULL THEN 0 ELSE 1 END + CASE WHEN NumberValue IS NULL THEN 0 ELSE 1 END)=1));
CREATE UNIQUE INDEX UX_RPValue_Field ON POLOXI.Legal_RPValue(TenantId,RecordId,FieldCode) WHERE IsDeleted=0;
END;

INSERT POLOXI.Legal_RPSection(SectionCode,Name,Description,SubtypeCode,SortOrder)
SELECT v.* FROM (VALUES
('PROPERTY','Property & parcels','Addresses, parcel identifiers, legal descriptions and use. Multiple parcels may be recorded separately.',NULL,10),
('PARTIES','Parties & interests','Owners, tenants, lenders, contractors and other interested persons; capacity and claimed interest remain supplied assertions.',NULL,20),
('TITLE','Title & recorded interests','Chain of title, deeds, liens, instruments and adverse claims. Recordation alone does not prove ownership.',NULL,30),
('LEASE','Tenancy & agreements','Lease terms, possession, rent, deposits and contractual obligations.','LANDLORD_TENANT',40),
('NOTICE','Notices & service','Notice content, dates, service method and proof; statutory sufficiency requires jurisdiction-specific review.',NULL,50),
('BOUNDARY','Boundary, easement & access','Survey, disputed extent, claimed rights, use and interference.','BOUNDARY_EASEMENT',60),
('DEFECT','Construction & condition','Defect allegations, work, inspections, expert findings and repair scope.','CONSTRUCTION_DEFECT',70),
('CLAIM','Claims, defenses & relief','Requested relief, legal basis, adverse conditions and unresolved prerequisites; no legal entitlement is presumed.',NULL,80),
('FINANCIAL','Financial claims & valuations','Rent, losses, repair costs and valuations with calculation basis and supporting source.',NULL,90),
('DEADLINE','Dates & deadlines','Trigger events, proposed deadlines and legal basis; entries do not calculate or verify legal deadlines.',NULL,100)
) v(SectionCode,Name,Description,SubtypeCode,SortOrder) WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_RPSection s WHERE s.SectionCode=v.SectionCode);

INSERT POLOXI.Legal_RPField(FieldCode,SectionCode,Name,DataType,IsRequired,MaxLength,SortOrder)
SELECT v.* FROM (VALUES
('ADDRESS','PROPERTY','Property address','TEXT',1,500,10),('PARCEL','PROPERTY','Parcel / assessor identifier','TEXT',0,160,20),('LEGAL_DESCRIPTION','PROPERTY','Legal description','MULTILINE',0,4000,30),('PROPERTY_USE','PROPERTY','Property use','OPTION',0,80,40),('PROPERTY_COUNTY','PROPERTY','Property county','TEXT',0,160,50),('PROPERTY_STATE','PROPERTY','Property state / region','TEXT',0,160,60),
('PARTY_NAME','PARTIES','Name','TEXT',1,200,10),('PARTY_ROLE','PARTIES','Role / capacity','OPTION',1,80,20),('PARTY_INTEREST','PARTIES','Claimed interest / capacity details','MULTILINE',0,2000,30),('PARTY_CONTACT','PARTIES','Contact / address','TEXT',0,500,40),
('INSTRUMENT','TITLE','Instrument / interest','OPTION',1,80,10),('RECORDING_NUMBER','TITLE','Recording / instrument number','TEXT',0,160,20),('RECORDING_DATE','TITLE','Recorded date','DATE',0,30,30),('GRANTOR','TITLE','Grantor / originating party','TEXT',0,200,40),('GRANTEE','TITLE','Grantee / interest holder','TEXT',0,200,50),('INTEREST_DETAILS','TITLE','Interest, priority and disputed scope','MULTILINE',0,4000,60),
('LEASE_START','LEASE','Agreement start','DATE',0,30,10),('LEASE_END','LEASE','Agreement end','DATE',0,30,20),('MONTHLY_RENT','LEASE','Periodic rent amount','NUMBER',0,40,30),('DEPOSIT','LEASE','Deposit amount','NUMBER',0,40,40),('POSSESSION_DATE','LEASE','Possession date','DATE',0,30,50),('LEASE_TERMS','LEASE','Terms, alleged breach and defenses','MULTILINE',1,4000,60),
('NOTICE_KIND','NOTICE','Notice category','OPTION',1,80,10),('NOTICE_DATE','NOTICE','Notice date','DATE',0,30,20),('SERVICE_DATE','NOTICE','Service date','DATE',0,30,30),('SERVICE_METHOD','NOTICE','Service method','OPTION',0,80,40),('NOTICE_RECIPIENT','NOTICE','Recipient','TEXT',0,200,50),('NOTICE_DETAILS','NOTICE','Content, service proof and objections','MULTILINE',0,4000,60),
('RIGHT_KIND','BOUNDARY','Claimed right','OPTION',1,80,10),('SURVEY_DATE','BOUNDARY','Survey date','DATE',0,30,20),('SURVEYOR','BOUNDARY','Surveyor / report reference','TEXT',0,300,30),('DISPUTED_AREA','BOUNDARY','Disputed area / access description','MULTILINE',1,4000,40),('USE_HISTORY','BOUNDARY','Use history and interference','MULTILINE',0,4000,50),
('DEFECT_KIND','DEFECT','Defect category','OPTION',1,80,10),('CONTRACTOR','DEFECT','Contractor / responsible party','TEXT',0,200,20),('COMPLETION_DATE','DEFECT','Work completion date','DATE',0,30,30),('DISCOVERY_DATE','DEFECT','Discovery date','DATE',0,30,40),('DEFECT_FINDINGS','DEFECT','Condition, alleged cause and expert findings','MULTILINE',1,4000,50),('REPAIR_SCOPE','DEFECT','Repair scope / mitigation','MULTILINE',0,4000,60),
('RELIEF_KIND','CLAIM','Requested relief','OPTION',1,80,10),('CLAIM_BASIS','CLAIM','Claim / defense and applicable authority','MULTILINE',1,4000,20),('DEFEATING_CONDITIONS','CLAIM','Adverse facts, defenses and disputed prerequisites','MULTILINE',0,4000,30),
('LOSS_KIND','FINANCIAL','Financial category','OPTION',1,80,10),('AMOUNT','FINANCIAL','Claimed amount','NUMBER',1,40,20),('CURRENCY','FINANCIAL','Currency','OPTION',1,80,30),('LOSS_START','FINANCIAL','Period start','DATE',0,30,40),('LOSS_END','FINANCIAL','Period end','DATE',0,30,50),('CALCULATION','FINANCIAL','Calculation, offsets and supporting source','MULTILINE',1,4000,60),
('EVENT_DATE','DEADLINE','Trigger event date','DATE',0,30,10),('DUE_DATE','DEADLINE','Proposed due date','DATE',0,30,20),('DEADLINE_BASIS','DEADLINE','Rule, trigger, exceptions and verification required','MULTILINE',1,4000,30)
) v(FieldCode,SectionCode,Name,DataType,IsRequired,MaxLength,SortOrder) WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_RPField f WHERE f.FieldCode=v.FieldCode);

INSERT POLOXI.Legal_RPOption(FieldCode,Code,Name,SortOrder)
SELECT v.FieldCode,v.Code,v.Name,ROW_NUMBER() OVER(PARTITION BY v.FieldCode ORDER BY v.Name)*10 FROM (VALUES
('PROPERTY_USE','RESIDENTIAL','Residential'),('PROPERTY_USE','COMMERCIAL','Commercial'),('PROPERTY_USE','MIXED','Mixed use'),('PROPERTY_USE','VACANT','Vacant land'),('PROPERTY_USE','AGRICULTURAL','Agricultural'),
('PARTY_ROLE','OWNER','Owner / claimed owner'),('PARTY_ROLE','TENANT','Tenant / occupant'),('PARTY_ROLE','LANDLORD','Landlord'),('PARTY_ROLE','LENDER','Lender / lienholder'),('PARTY_ROLE','CONTRACTOR','Contractor'),('PARTY_ROLE','NEIGHBOR','Adjoining owner'),('PARTY_ROLE','OTHER','Other interested party'),
('INSTRUMENT','DEED','Deed'),('INSTRUMENT','LIEN','Lien / security instrument'),('INSTRUMENT','EASEMENT','Easement'),('INSTRUMENT','COVENANT','Covenant / restriction'),('INSTRUMENT','ADVERSE_CLAIM','Adverse title claim'),
('NOTICE_KIND','TERMINATION','Termination / possession'),('NOTICE_KIND','DEFAULT','Default / cure'),('NOTICE_KIND','DEFECT','Construction defect'),('NOTICE_KIND','DEMAND','Demand / objection'),('NOTICE_KIND','OTHER','Other notice'),
('SERVICE_METHOD','PERSONAL','Personal service'),('SERVICE_METHOD','MAIL','Mail'),('SERVICE_METHOD','POSTING','Posting'),('SERVICE_METHOD','ELECTRONIC','Electronic'),('SERVICE_METHOD','OTHER','Other / disputed'),
('RIGHT_KIND','BOUNDARY','Boundary location'),('RIGHT_KIND','EXPRESS','Express easement'),('RIGHT_KIND','PRESCRIPTIVE','Claimed prescriptive right'),('RIGHT_KIND','IMPLIED','Claimed implied right'),('RIGHT_KIND','ENCROACHMENT','Encroachment'),
('DEFECT_KIND','STRUCTURAL','Structural'),('DEFECT_KIND','WATER','Water intrusion'),('DEFECT_KIND','SYSTEMS','Building systems'),('DEFECT_KIND','SITE','Site / drainage'),('DEFECT_KIND','OTHER','Other defect'),
('RELIEF_KIND','DECLARATORY','Declaratory relief'),('RELIEF_KIND','QUIET_TITLE','Quiet title'),('RELIEF_KIND','INJUNCTION','Injunction'),('RELIEF_KIND','POSSESSION','Possession'),('RELIEF_KIND','DAMAGES','Damages'),('RELIEF_KIND','REPAIR','Repair / specific performance'),
('LOSS_KIND','RENT','Rent / arrears'),('LOSS_KIND','REPAIR','Repair cost'),('LOSS_KIND','VALUE','Diminution / valuation'),('LOSS_KIND','USE','Loss of use'),('LOSS_KIND','DEPOSIT','Deposit / offset'),('LOSS_KIND','OTHER','Other claimed loss'),('CURRENCY','USD','USD'),('CURRENCY','CAD','CAD'),('CURRENCY','GBP','GBP'),('CURRENCY','EUR','EUR')
) v(FieldCode,Code,Name) WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_RPOption o WHERE o.FieldCode=v.FieldCode AND o.Code=v.Code AND o.TenantId IS NULL AND o.IsDeleted=0);

DECLARE @Pack UNIQUEIDENTIFIER=(SELECT TOP 1 DecisionDomainPackId FROM POLOXI.Legal_DecisionDomainPack WHERE PackCode='REAL_PROPERTY' AND TenantId IS NULL AND IsDeleted=0);
IF @Pack IS NULL BEGIN
 SET @Pack=NEWID();
 INSERT POLOXI.Legal_DecisionDomainPack(DecisionDomainPackId,PackCode,PracticeAreaCode,Name,Description,IsDefault,IsActive,SortOrder,MatterTypeCode)
 VALUES(@Pack,'REAL_PROPERTY','REAL_PROPERTY','Real Property','Property litigation semantics. Supplied title, tenancy, survey and defect records are assertions, not proof; POLOXI owns verification and reasoning.',1,1,80,'REAL_PROPERTY');
END;
INSERT POLOXI.Legal_DecisionDomainPackDimension(DecisionDomainPackId,DimensionCode,Name,Description,SortOrder)
SELECT @Pack,s.SectionCode,s.Name,s.Description,s.SortOrder FROM POLOXI.Legal_RPSection s WHERE s.IsDeleted=0 AND NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainPackDimension d WHERE d.DecisionDomainPackId=@Pack AND d.DimensionCode=s.SectionCode AND d.IsDeleted=0);
INSERT POLOXI.Legal_DecisionDomainPackEvidenceType(DecisionDomainPackId,EvidenceTypeCode,Name,DimensionCode,Description,SortOrder)
SELECT @Pack,v.Code,v.Name,v.Dimension,v.Description,v.SortOrder FROM (VALUES
('PROPERTY_RECORD','Property / parcel record','PROPERTY','Official parcel identifiers and legal description; verify identity separately from title.',10),('PARTY_CAPACITY','Party capacity record','PARTIES','Authority, ownership or occupancy capacity records.',20),('RECORDED_INSTRUMENT','Recorded instrument','TITLE','Original deed, lien or recorded interest and chain of title.',30),('LEASE_AGREEMENT','Lease / agreement','LEASE','Executed agreement, amendments and possession terms.',40),('NOTICE_SERVICE','Notice / service proof','NOTICE','Notice content, delivery proof and dates.',50),('SURVEY_ACCESS','Survey / access record','BOUNDARY','Survey, maps, recorded rights and use history.',60),('DEFECT_REPORT','Defect / expert report','DEFECT','Inspection findings, causation foundation and repair scope.',70),('PLEADING_AUTHORITY','Pleading / authority','CLAIM','Actual claims, defenses and independently verified applicable legal sources.',80),('LOSS_LEDGER','Financial ledger / estimate','FINANCIAL','Itemized losses, invoices, rent ledgers, valuations and offsets.',90),('PROCEDURAL_DATE','Procedural date record','DEADLINE','Trigger event and rule sources; deadline requires legal verification.',100)
) v(Code,Name,Dimension,Description,SortOrder) WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainPackEvidenceType e WHERE e.DecisionDomainPackId=@Pack AND e.EvidenceTypeCode=v.Code AND e.IsDeleted=0);
INSERT POLOXI.Legal_DecisionDomainPackVerificationProfile(DecisionDomainPackId,ProfileCode,Name,EvidenceTypeCode,Description,SortOrder)
SELECT @Pack,'RP_'+e.DimensionCode,e.Name+' verification',e.EvidenceTypeCode,'Verify source identity, exact passage, proposition support and jurisdiction-specific applicability separately. Document existence does not establish entitlement.',e.SortOrder
FROM POLOXI.Legal_DecisionDomainPackEvidenceType e WHERE e.DecisionDomainPackId=@Pack AND e.IsDeleted=0 AND NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainPackVerificationProfile p WHERE p.DecisionDomainPackId=@Pack AND p.ProfileCode='RP_'+e.DimensionCode AND p.IsDeleted=0);
INSERT POLOXI.Legal_DecisionDomainConcept(DecisionDomainPackId,ConceptCode,DimensionCode,Name,Description,ConceptKindCode,SourceClassCode,VerificationProfileCode,MatterTypeCode,IsRequiredCoverage,SortOrder)
SELECT @Pack,'RP_'+s.SectionCode,s.SectionCode,s.Name,s.Description,'FACTUAL','DOCUMENT','RP_'+s.SectionCode,s.SubtypeCode,0,s.SortOrder
FROM POLOXI.Legal_RPSection s WHERE s.IsDeleted=0 AND NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainConcept c WHERE c.DecisionDomainPackId=@Pack AND c.ConceptCode='RP_'+s.SectionCode AND c.IsDeleted=0);
COMMIT;
