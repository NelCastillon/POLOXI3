SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;
DECLARE @Pack UNIQUEIDENTIFIER=(SELECT DecisionDomainPackId FROM POLOXI.Legal_DecisionDomainPack WHERE PackCode=N'REAL_PROPERTY' AND TenantId IS NULL AND IsDeleted=0);
IF @Pack IS NULL THROW 51000,'Real Property configuration must exist first.',1;
IF COL_LENGTH(N'POLOXI.Legal_RPProfile',N'DecisionContractCode') IS NULL
 ALTER TABLE POLOXI.Legal_RPProfile ADD DecisionContractCode NVARCHAR(60) NULL;

DECLARE @Contracts TABLE(Code NVARCHAR(60),Name NVARCHAR(200),Question NVARCHAR(600),Subtype NVARCHAR(120),Dimension NVARCHAR(60),Evidence NVARCHAR(60));
INSERT @Contracts VALUES
(N'RP_PROCEDURAL',N'Pending motion disposition',N'What disposition is supported for the identified pending motion under its governing procedural standard?',NULL,N'CLAIM',N'COURT_ORDER'),
(N'RP_TITLE',N'Competing title claims',N'What disposition is supported for the identified competing interests in the specified parcel?',N'QUIET_TITLE',N'TITLE',N'RECORDED_INSTRUMENT'),
(N'RP_POSSESSION',N'Possession and tenancy relief',N'What disposition is supported for the identified request for possession or tenancy relief?',N'LANDLORD_TENANT',N'LEASE',N'LEASE_AGREEMENT'),
(N'RP_BOUNDARY',N'Boundary and access relief',N'What disposition is supported for the specified boundary, encroachment or access claim?',N'BOUNDARY_EASEMENT',N'BOUNDARY',N'SURVEY_ACCESS'),
(N'RP_DEFECT',N'Construction defect relief',N'What disposition is supported for the identified construction obligation, alleged defect and requested relief?',N'CONSTRUCTION_DEFECT',N'DEFECT',N'DEFECT_REPORT'),
(N'RP_RESOLUTION',N'Negotiated resolution pathway',N'Which next resolution pathway is supported for the identified dispute and client objective?',NULL,N'RESOLUTION',N'RESOLUTION_DOCUMENT');
INSERT POLOXI.Legal_DecisionDomainPackDecisionContract(DecisionDomainPackId,ContractCode,ContractKind,Name,Description,DecisionQuestion,SortOrder)
SELECT @Pack,c.Code,CASE WHEN c.Code=N'RP_RESOLUTION' THEN N'MATTER_RESOLUTION' ELSE N'PROCEDURAL_DISPOSITION' END,c.Name,
 N'Explicit attorney selection required. This question defines a separate competition; source-grounded governing rules and case-specific claims remain necessary.',c.Question,ROW_NUMBER() OVER(ORDER BY c.Code)*10
FROM @Contracts c WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainPackDecisionContract x WHERE x.DecisionDomainPackId=@Pack AND x.ContractCode=c.Code AND x.TenantId IS NULL AND x.IsDeleted=0);
DECLARE @Outcomes TABLE(Code NVARCHAR(60),Contract NVARCHAR(60),Name NVARCHAR(200));
INSERT @Outcomes VALUES
(N'RP_P_FULL',N'RP_PROCEDURAL',N'Grant the identified motion in full'),(N'RP_P_PART',N'RP_PROCEDURAL',N'Grant the identified motion in part'),(N'RP_P_DENY',N'RP_PROCEDURAL',N'Deny the identified motion'),(N'RP_P_DEFER',N'RP_PROCEDURAL',N'Defer disposition or require further proceedings'),
(N'RP_T_CLAIM',N'RP_TITLE',N'Recognize the identified claimant interest'),(N'RP_T_ADVERSE',N'RP_TITLE',N'Recognize the identified competing interest'),(N'RP_T_PART',N'RP_TITLE',N'Recognize limited or divided interests'),(N'RP_T_FURTHER',N'RP_TITLE',N'Require further title proceedings or proof'),
(N'RP_L_GRANT',N'RP_POSSESSION',N'Grant the identified possession or tenancy relief'),(N'RP_L_PART',N'RP_POSSESSION',N'Grant limited or conditional tenancy relief'),(N'RP_L_DENY',N'RP_POSSESSION',N'Deny the identified possession or tenancy relief'),(N'RP_L_FURTHER',N'RP_POSSESSION',N'Require further tenancy proceedings or proof'),
(N'RP_B_GRANT',N'RP_BOUNDARY',N'Recognize the specified boundary or access claim'),(N'RP_B_LIMIT',N'RP_BOUNDARY',N'Recognize a limited boundary or access entitlement'),(N'RP_B_DENY',N'RP_BOUNDARY',N'Reject the specified boundary or access claim'),(N'RP_B_FURTHER',N'RP_BOUNDARY',N'Require further boundary or access proceedings'),
(N'RP_D_GRANT',N'RP_DEFECT',N'Grant the identified construction defect relief'),(N'RP_D_PART',N'RP_DEFECT',N'Grant limited construction defect relief'),(N'RP_D_DENY',N'RP_DEFECT',N'Deny the identified construction defect relief'),(N'RP_D_FURTHER',N'RP_DEFECT',N'Require further construction defect proof or proceedings'),
(N'RP_R_NEGOTIATE',N'RP_RESOLUTION',N'Continue structured negotiation'),(N'RP_R_MEDIATE',N'RP_RESOLUTION',N'Pursue mediation or agreed dispute resolution'),(N'RP_R_ACCEPT',N'RP_RESOLUTION',N'Accept the identified documented proposal subject to authorization'),(N'RP_R_LITIGATE',N'RP_RESOLUTION',N'Continue adjudication of the identified dispute');
INSERT POLOXI.Legal_DecisionDomainPackOutcomeCandidate(DecisionDomainPackId,OutcomeCode,Name,Description,RoleCode,RequiresVerification,MatterTypeCode,DecisionContractCode,ContractKind,SortOrder)
SELECT @Pack,o.Code,o.Name,N'Candidate pathway, not an established result. Evaluate only within the explicitly selected question and verified evidence boundaries.',N'PATHWAY',1,c.Subtype,c.Code,
 CASE WHEN c.Code=N'RP_RESOLUTION' THEN N'MATTER_RESOLUTION' ELSE N'PROCEDURAL_DISPOSITION' END,ROW_NUMBER() OVER(ORDER BY o.Code)*10
FROM @Outcomes o JOIN @Contracts c ON c.Code=o.Contract
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainPackOutcomeCandidate x WHERE x.DecisionDomainPackId=@Pack AND x.OutcomeCode=o.Code AND x.TenantId IS NULL AND x.IsDeleted=0);
-- No fabricated directional scores: a dimension alone cannot support a claimant over its opponent.
INSERT POLOXI.Legal_DecisionDomainPackOutcomeCandidateDimension(DecisionDomainPackId,OutcomeCode,DimensionCode,DirectionCode,Weight,IsEssentialElement,Rationale,SortOrder)
SELECT @Pack,o.Code,c.Dimension,N'UNKNOWN',0,0,N'Unscored review dimension. Direction and magnitude must come from verified candidate-specific propositions; this mapping supplies no preference.',10
FROM @Outcomes o JOIN @Contracts c ON c.Code=o.Contract
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainPackOutcomeCandidateDimension x WHERE x.DecisionDomainPackId=@Pack AND x.OutcomeCode=o.Code AND x.DimensionCode=c.Dimension AND x.TenantId IS NULL AND x.IsDeleted=0);
INSERT POLOXI.Legal_DecisionDomainPackOutcomeCandidateEvidenceRequirement(DecisionDomainPackId,OutcomeCode,EvidenceTypeCode,IsEssential,MinVerificationProfileCode,Rationale,SortOrder)
SELECT @Pack,o.Code,v.Evidence,0,N'RP_'+v.Dimension,N'Corroborating review category, not a universal documentary prerequisite. Apply case-specific readiness requirements and verify each actual proposition.',v.SortOrder
FROM @Outcomes o JOIN @Contracts c ON c.Code=o.Contract
CROSS APPLY(VALUES(c.Evidence,c.Dimension,10),(N'APPLICABLE_AUTHORITY',N'CLAIM',20),(N'PROPERTY_RECORD',N'PROPERTY',30))v(Evidence,Dimension,SortOrder)
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainPackOutcomeCandidateEvidenceRequirement x WHERE x.DecisionDomainPackId=@Pack AND x.OutcomeCode=o.Code AND x.EvidenceTypeCode=v.Evidence AND x.TenantId IS NULL AND x.IsDeleted=0);
COMMIT TRANSACTION;
