SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'Submissions.BoundPolicy') AND name=N'UX_BoundPolicy_Tenant_Policy')
	CREATE UNIQUE INDEX UX_BoundPolicy_Tenant_Policy ON Submissions.BoundPolicy(TenantId,PolicyId);
GO
IF OBJECT_ID(N'Policy.PolicyLocation',N'U') IS NULL
BEGIN
	CREATE TABLE Policy.PolicyLocation(
		PolicyLocationId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
		TenantId UNIQUEIDENTIFIER NOT NULL,
		PolicyId UNIQUEIDENTIFIER NOT NULL,
		LocationNumber NVARCHAR(50) NOT NULL,
		Description NVARCHAR(250) NULL,
		AddressLine1 NVARCHAR(250) NOT NULL,
		AddressLine2 NVARCHAR(250) NULL,
		City NVARCHAR(100) NOT NULL,
		StateProvince NVARCHAR(100) NOT NULL,
		PostalCode NVARCHAR(20) NOT NULL,
		CountryCode CHAR(2) NOT NULL REFERENCES Master.Country(CountryCode),
		SourceDocumentId UNIQUEIDENTIFIER NULL REFERENCES DMS.Document(DocumentId),
		SourceReference NVARCHAR(250) NULL,
		VerifiedDateUtc DATETIME2 NULL,
		VerifiedByUserId UNIQUEIDENTIFIER NULL,
		CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
		CreatedByUserId UNIQUEIDENTIFIER NULL,
		ModifiedDateUtc DATETIME2 NULL,
		ModifiedByUserId UNIQUEIDENTIFIER NULL,
		IsDeleted BIT NOT NULL DEFAULT 0,
		RowVersion ROWVERSION NOT NULL,
		CONSTRAINT FK_PolicyLocation_Policy FOREIGN KEY(TenantId,PolicyId) REFERENCES Submissions.BoundPolicy(TenantId,PolicyId),
		CONSTRAINT CK_PolicyLocation_Source CHECK(SourceDocumentId IS NULL OR (SourceReference IS NOT NULL AND VerifiedDateUtc IS NOT NULL AND VerifiedByUserId IS NOT NULL))
	);
	CREATE UNIQUE INDEX UX_PolicyLocation_Number ON Policy.PolicyLocation(TenantId,PolicyId,LocationNumber) WHERE IsDeleted=0;
	CREATE INDEX IX_PolicyLocation_Policy ON Policy.PolicyLocation(TenantId,PolicyId,IsDeleted);
END;
GO
IF OBJECT_ID(N'Policy.PolicyReinsurance',N'U') IS NULL
BEGIN
	CREATE TABLE Policy.PolicyReinsurance(
		PolicyReinsuranceId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
		TenantId UNIQUEIDENTIFIER NOT NULL,
		PolicyId UNIQUEIDENTIFIER NOT NULL,
		AgreementReference NVARCHAR(100) NOT NULL,
		ReinsurerName NVARCHAR(250) NOT NULL,
		EffectiveDate DATE NOT NULL,
		ExpirationDate DATE NOT NULL,
		CurrencyCode CHAR(3) NOT NULL REFERENCES Master.Currency(CurrencyCode),
		CededSharePercent DECIMAL(9,6) NULL,
		CededPremium DECIMAL(18,2) NULL,
		AttachmentAmount DECIMAL(18,2) NULL,
		LimitAmount DECIMAL(18,2) NULL,
		Notes NVARCHAR(2000) NULL,
		SourceDocumentId UNIQUEIDENTIFIER NULL REFERENCES DMS.Document(DocumentId),
		SourceReference NVARCHAR(250) NULL,
		VerifiedDateUtc DATETIME2 NULL,
		VerifiedByUserId UNIQUEIDENTIFIER NULL,
		CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
		CreatedByUserId UNIQUEIDENTIFIER NULL,
		ModifiedDateUtc DATETIME2 NULL,
		ModifiedByUserId UNIQUEIDENTIFIER NULL,
		IsDeleted BIT NOT NULL DEFAULT 0,
		RowVersion ROWVERSION NOT NULL,
		CONSTRAINT FK_PolicyReinsurance_Policy FOREIGN KEY(TenantId,PolicyId) REFERENCES Submissions.BoundPolicy(TenantId,PolicyId),
		CONSTRAINT CK_PolicyReinsurance_Dates CHECK(ExpirationDate>EffectiveDate),
		CONSTRAINT CK_PolicyReinsurance_Amounts CHECK((CededSharePercent IS NULL OR CededSharePercent BETWEEN 0 AND 100) AND (CededPremium IS NULL OR CededPremium>=0) AND (AttachmentAmount IS NULL OR AttachmentAmount>=0) AND (LimitAmount IS NULL OR LimitAmount>=0)),
		CONSTRAINT CK_PolicyReinsurance_Source CHECK(SourceDocumentId IS NULL OR (SourceReference IS NOT NULL AND VerifiedDateUtc IS NOT NULL AND VerifiedByUserId IS NOT NULL))
	);
	CREATE UNIQUE INDEX UX_PolicyReinsurance_Agreement ON Policy.PolicyReinsurance(TenantId,PolicyId,AgreementReference,EffectiveDate) WHERE IsDeleted=0;
	CREATE INDEX IX_PolicyReinsurance_Policy ON Policy.PolicyReinsurance(TenantId,PolicyId,IsDeleted);
END;
GO
