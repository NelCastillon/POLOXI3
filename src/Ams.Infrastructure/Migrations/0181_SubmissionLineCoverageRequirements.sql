SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'Submissions.SubmissionLine') AND name=N'UX_SubmissionLine_Tenant_Line')
	CREATE UNIQUE INDEX UX_SubmissionLine_Tenant_Line ON Submissions.SubmissionLine(TenantId,SubmissionLineId);
IF OBJECT_ID(N'Submissions.SubmissionLineCoverageRequirement',N'U') IS NULL
BEGIN
	CREATE TABLE Submissions.SubmissionLineCoverageRequirement
	(
		CoverageRequirementId uniqueidentifier NOT NULL CONSTRAINT PK_SubmissionLineCoverageRequirement PRIMARY KEY DEFAULT NEWID(),
		TenantId uniqueidentifier NOT NULL,
		SubmissionLineId uniqueidentifier NOT NULL,
		OccurrenceLimit decimal(18,2) NULL,
		AggregateLimit decimal(18,2) NULL,
		Sublimit decimal(18,2) NULL,
		Deductible decimal(18,2) NULL,
		Retention decimal(18,2) NULL,
		CoveredOperations nvarchar(2000) NULL,
		FormsAndEndorsements nvarchar(2000) NULL,
		Exclusions nvarchar(2000) NULL,
		Conditions nvarchar(2000) NULL,
		SourceQuote nvarchar(2000) NULL,
		CreatedDateUtc datetime2 NOT NULL CONSTRAINT DF_SubmissionLineCoverageRequirement_Created DEFAULT SYSUTCDATETIME(),
		CreatedByUserId uniqueidentifier NULL,
		ModifiedDateUtc datetime2 NULL,
		ModifiedByUserId uniqueidentifier NULL,
		IsDeleted bit NOT NULL CONSTRAINT DF_SubmissionLineCoverageRequirement_Deleted DEFAULT 0,
		CONSTRAINT FK_SubmissionLineCoverageRequirement_Line FOREIGN KEY(TenantId,SubmissionLineId) REFERENCES Submissions.SubmissionLine(TenantId,SubmissionLineId),
		CONSTRAINT CK_SubmissionLineCoverageRequirement_Amounts CHECK
		((OccurrenceLimit IS NULL OR OccurrenceLimit BETWEEN 0 AND 999999999999) AND
		 (AggregateLimit IS NULL OR AggregateLimit BETWEEN 0 AND 999999999999) AND
		 (Sublimit IS NULL OR Sublimit BETWEEN 0 AND 999999999999) AND
		 (Deductible IS NULL OR Deductible BETWEEN 0 AND 999999999999) AND
		 (Retention IS NULL OR Retention BETWEEN 0 AND 999999999999)),
		CONSTRAINT CK_SubmissionLineCoverageRequirement_Content CHECK
		(OccurrenceLimit IS NOT NULL OR AggregateLimit IS NOT NULL OR Sublimit IS NOT NULL OR Deductible IS NOT NULL OR Retention IS NOT NULL OR
		 NULLIF(LTRIM(RTRIM(CoveredOperations)),N'') IS NOT NULL OR NULLIF(LTRIM(RTRIM(FormsAndEndorsements)),N'') IS NOT NULL OR
		 NULLIF(LTRIM(RTRIM(Exclusions)),N'') IS NOT NULL OR NULLIF(LTRIM(RTRIM(Conditions)),N'') IS NOT NULL)
	);
	CREATE UNIQUE INDEX UX_SubmissionLineCoverageRequirement_Active ON Submissions.SubmissionLineCoverageRequirement(TenantId,SubmissionLineId) WHERE IsDeleted=0;
END;
