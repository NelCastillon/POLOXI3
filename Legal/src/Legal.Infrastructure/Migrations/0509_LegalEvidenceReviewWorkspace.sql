-- Human evidence review is advisory: this migration never updates either reasoning graph.
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'POLOXI.Legal_MatterDocument',N'U') IS NULL OR OBJECT_ID(N'POLOXI.Legal_DocumentPassage',N'U') IS NULL
	THROW 51050, 'Authoritative document and passage schema is required.', 1;

IF OBJECT_ID(N'POLOXI.Legal_EvidenceWorkspaceOption',N'U') IS NULL
CREATE TABLE POLOXI.Legal_EvidenceWorkspaceOption (
	CategoryCode NVARCHAR(60) NOT NULL, Code NVARCHAR(60) NOT NULL, Name NVARCHAR(160) NOT NULL,
	Description NVARCHAR(1000) NULL, Icon NVARCHAR(80) NULL, SortOrder INT NOT NULL, IsDefault BIT NOT NULL DEFAULT 0,
	TenantId UNIQUEIDENTIFIER NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NULL,
	ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0,
	CONSTRAINT PK_EvidenceWorkspaceOption PRIMARY KEY(CategoryCode,Code)
);
DECLARE @Options TABLE(CategoryCode NVARCHAR(60),Code NVARCHAR(60),Name NVARCHAR(160),Description NVARCHAR(1000),Icon NVARCHAR(80),SortOrder INT,IsDefault BIT);
INSERT @Options VALUES
(N'VIEW',N'ALL',N'All Evidence',N'Search the original record and run evidence.',N'bi-collection',10,0),
(N'VIEW',N'REVIEW',N'Review Queue',N'New sources and passage links awaiting human review.',N'bi-inbox',20,1),
(N'VIEW',N'ISSUE',N'Proof by Issue',N'Propositions, supporting and contrary passages, and remaining proof gaps.',N'bi-diagram-3',30,0),
(N'VIEW',N'CHRONOLOGY',N'Chronology',N'Source-linked events; event dates and document dates remain separate.',N'bi-clock-history',40,0),
(N'VIEW',N'CONFLICT',N'Conflicts & Gaps',N'Affirmative contrary evidence is separate from missing proof.',N'bi-intersect',50,0),
(N'VIEW',N'PACKET',N'Exhibits & Work Product',N'Reviewed excerpts and source citations, with an exact export preview.',N'bi-journal-bookmark',60,0),
(N'FILTER',N'REVIEW',N'Needs review',N'New documents and unreviewed passage links.',N'bi-inbox',10,0),
(N'FILTER',N'CONFLICT',N'Material conflicts',N'Human-flagged material conflicts or contrary passages on decision-authoritative propositions.',N'bi-intersect',20,0),
(N'FILTER',N'GAP',N'Proof gaps',N'Recorded proof gaps and authoritative propositions without supporting corpus passages.',N'bi-bullseye',30,0),
(N'FILTER',N'QUALITY',N'Document issues',N'Recorded quality flags or failed source processing.',N'bi-file-earmark-break',40,0),
(N'DOCUMENT_REVIEW',N'UNREVIEWED',N'Needs review',N'No human document review recorded.',N'bi-inbox',10,1),
(N'DOCUMENT_REVIEW',N'IN_REVIEW',N'In review',N'Assigned for source review.',N'bi-person-check',20,0),
(N'DOCUMENT_REVIEW',N'REVIEWED',N'Reviewed',N'Source reviewed; this is not evidence admission or authentication.',N'bi-check2-circle',30,0),
(N'DOCUMENT_REVIEW',N'FOLLOW_UP',N'Follow-up required',N'A record request or quality issue remains outstanding.',N'bi-flag',40,0),
(N'LINK_REVIEW',N'PROPOSED',N'Suggested / unreviewed',N'Not confirmed by a human reviewer.',NULL,10,1),
(N'LINK_REVIEW',N'CONFIRMED',N'Human confirmed',N'Link reviewed; core admission and scoring gates are unchanged.',NULL,20,0),
(N'LINK_REVIEW',N'CORRECTED',N'Human corrected',N'Human correction retained separately from extracted text.',NULL,30,0),
(N'LINK_REVIEW',N'REJECTED',N'Human rejected',N'Rejected review suggestion retained in history.',NULL,40,0),
(N'RELATIONSHIP',N'SUPPORTS',N'Supports',N'The passage supports the stated proposition.',NULL,10,1),
(N'RELATIONSHIP',N'CONTRADICTS',N'Contradicts',N'Affirmative contrary evidence, not simply missing proof.',NULL,20,0),
(N'RELATIONSHIP',N'QUALIFIES',N'Qualifies',N'The passage narrows or limits the proposition.',NULL,30,0),
(N'RELATIONSHIP',N'CONTEXT',N'Provides context',N'Context only; not proof of the proposition.',NULL,40,0),
(N'QUALITY',N'NONE',N'No issue recorded',NULL,NULL,10,1),
(N'QUALITY',N'MISSING_PAGES',N'Missing pages',NULL,NULL,20,0),
(N'QUALITY',N'UNREADABLE',N'Unreadable scan',NULL,NULL,30,0),
(N'QUALITY',N'OCR_REVIEW',N'OCR needs visual review',NULL,NULL,40,0),
(N'QUALITY',N'VERSION_CONCERN',N'Questionable / incomplete version',NULL,NULL,50,0),
(N'PACKET_TYPE',N'DEPOSITION',N'Deposition packet',N'Reviewed testimony, prior statements and exhibits.',NULL,10,1),
(N'PACKET_TYPE',N'DEMAND',N'Demand packet',N'Issue-organized reviewed factual excerpts.',NULL,20,0),
(N'PACKET_TYPE',N'MOTION',N'Motion / brief packet',N'Factual exhibit citations kept separate from legal authorities.',NULL,30,0),
(N'PACKET_TYPE',N'EXHIBIT',N'Proposed exhibit list',N'Proposed exhibit references are not court-admitted exhibits.',NULL,40,0),
(N'TASK_STATUS',N'OPEN',N'Open',NULL,NULL,10,1),
(N'TASK_STATUS',N'RESOLVED',N'Resolved',NULL,NULL,20,0),
(N'TASK_STATUS',N'DISMISSED',N'Dismissed',NULL,NULL,30,0),
(N'TASK_KIND',N'EVIDENCE_REVIEW',N'Evidence proof-gap follow-up',NULL,NULL,10,1),
(N'TASK_PRIORITY',N'NORMAL',N'Normal',NULL,NULL,10,1),
(N'TASK_PRIORITY',N'HIGH',N'High',NULL,NULL,20,0),
(N'SOURCE_TYPE',N'CLIENT',N'Client supplied',NULL,NULL,10,1),
(N'SOURCE_TYPE',N'PRODUCTION',N'Party production',NULL,NULL,20,0),
(N'SOURCE_TYPE',N'PROVIDER',N'Provider / custodian',NULL,NULL,30,0),
(N'SOURCE_TYPE',N'PUBLIC_RECORD',N'Public record',NULL,NULL,40,0),
(N'SOURCE_TYPE',N'OTHER',N'Other collection source',NULL,NULL,50,0);
INSERT POLOXI.Legal_EvidenceWorkspaceOption(CategoryCode,Code,Name,Description,Icon,SortOrder,IsDefault)
SELECT o.CategoryCode,o.Code,o.Name,o.Description,o.Icon,o.SortOrder,o.IsDefault FROM @Options o
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_EvidenceWorkspaceOption x WHERE x.CategoryCode=o.CategoryCode AND x.Code=o.Code);

IF OBJECT_ID(N'POLOXI.Legal_EvidenceDocumentReview',N'U') IS NULL
CREATE TABLE POLOXI.Legal_EvidenceDocumentReview (
	LegalDocumentId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY REFERENCES POLOXI.Legal_MatterDocument(LegalDocumentId),
	DecisionMatterId UNIQUEIDENTIFIER NOT NULL REFERENCES POLOXI.Legal_DecisionMatter(DecisionMatterId),
	Title NVARCHAR(500) NULL, Summary NVARCHAR(4000) NULL, SourceName NVARCHAR(300) NULL,
	AuthorName NVARCHAR(300) NULL, SenderName NVARCHAR(300) NULL, RecipientName NVARCHAR(300) NULL,
	DocumentDateUtc DATETIME2 NULL, ReceivedDateUtc DATETIME2 NULL,
	ReviewCode NVARCHAR(60) NOT NULL, QualityCode NVARCHAR(60) NOT NULL, AssignedToUserId UNIQUEIDENTIFIER NULL,
	IsConfidential BIT NOT NULL DEFAULT 0, IsPotentialPrivilege BIT NOT NULL DEFAULT 0, IsWorkProduct BIT NOT NULL DEFAULT 0,
	NeedsRedaction BIT NOT NULL DEFAULT 0, IsRestricted BIT NOT NULL DEFAULT 0, AllowExport BIT NOT NULL DEFAULT 0,
	FoundationNotes NVARCHAR(4000) NULL, ObjectionNotes NVARCHAR(4000) NULL, StipulationNotes NVARCHAR(4000) NULL,
	TenantId UNIQUEIDENTIFIER NOT NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NULL,
	ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0, RowVersion ROWVERSION NOT NULL
);

IF OBJECT_ID(N'POLOXI.Legal_EvidencePassageReview',N'U') IS NULL
CREATE TABLE POLOXI.Legal_EvidencePassageReview (
	PassageReviewId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(),
	DecisionMatterId UNIQUEIDENTIFIER NOT NULL REFERENCES POLOXI.Legal_DecisionMatter(DecisionMatterId),
	LegalDocumentVersionId UNIQUEIDENTIFIER NOT NULL REFERENCES POLOXI.Legal_MatterDocumentVersion(LegalDocumentVersionId),
	LegalDocumentPassageId UNIQUEIDENTIFIER NOT NULL REFERENCES POLOXI.Legal_DocumentPassage(LegalDocumentPassageId),
	LegalFactPropositionId UNIQUEIDENTIFIER NULL REFERENCES POLOXI.Legal_MatterFactProposition(LegalFactPropositionId),
	LegalEvidenceItemId UNIQUEIDENTIFIER NULL REFERENCES POLOXI.Legal_MatterEvidenceItem(LegalEvidenceItemId),
	SourceVersionHash CHAR(64) NOT NULL, QuotedText NVARCHAR(MAX) NOT NULL, StartOffset INT NOT NULL, EndOffset INT NOT NULL,
	RelationshipCode NVARCHAR(60) NOT NULL, ReviewCode NVARCHAR(60) NOT NULL, IssueCode NVARCHAR(160) NULL,
	AttributedTo NVARCHAR(300) NULL, RecordedBy NVARCHAR(300) NULL, Assessment NVARCHAR(4000) NULL,
	ProofGap NVARCHAR(4000) NULL, NextAction NVARCHAR(4000) NULL, CorrectedText NVARCHAR(4000) NULL, IsMaterial BIT NOT NULL DEFAULT 0,
	ReviewedByUserId UNIQUEIDENTIFIER NOT NULL, ReviewedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
	TenantId UNIQUEIDENTIFIER NOT NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NULL,
	ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0, RowVersion ROWVERSION NOT NULL,
	CONSTRAINT CK_EvidencePassageReview_Span CHECK(StartOffset>=0 AND EndOffset>StartOffset AND LEN(QuotedText)>0)
);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'POLOXI.Legal_EvidencePassageReview') AND name=N'IX_EvidencePassageReview_Matter')
CREATE INDEX IX_EvidencePassageReview_Matter ON POLOXI.Legal_EvidencePassageReview(TenantId,DecisionMatterId,IsDeleted,ReviewCode);

IF OBJECT_ID(N'POLOXI.Legal_EvidenceChronologyEvent',N'U') IS NULL
CREATE TABLE POLOXI.Legal_EvidenceChronologyEvent (
	EventId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(),
	DecisionMatterId UNIQUEIDENTIFIER NOT NULL REFERENCES POLOXI.Legal_DecisionMatter(DecisionMatterId),
	PassageReviewId UNIQUEIDENTIFIER NOT NULL REFERENCES POLOXI.Legal_EvidencePassageReview(PassageReviewId),
	Title NVARCHAR(400) NOT NULL, EventDateUtc DATETIME2 NOT NULL, DocumentDateUtc DATETIME2 NULL,
	IsDateDisputed BIT NOT NULL DEFAULT 0, Accounts NVARCHAR(4000) NULL,
	TenantId UNIQUEIDENTIFIER NOT NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NULL,
	ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0, RowVersion ROWVERSION NOT NULL
);

IF COL_LENGTH(N'POLOXI.Legal_DecisionReviewTask',N'DueDateUtc') IS NULL
	ALTER TABLE POLOXI.Legal_DecisionReviewTask ADD DueDateUtc DATETIME2 NULL;
IF OBJECT_ID(N'POLOXI.Legal_EvidenceTaskSource',N'U') IS NULL
CREATE TABLE POLOXI.Legal_EvidenceTaskSource (
	DecisionReviewTaskId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY REFERENCES POLOXI.Legal_DecisionReviewTask(DecisionReviewTaskId),
	DecisionMatterId UNIQUEIDENTIFIER NOT NULL REFERENCES POLOXI.Legal_DecisionMatter(DecisionMatterId),
	PassageReviewId UNIQUEIDENTIFIER NULL REFERENCES POLOXI.Legal_EvidencePassageReview(PassageReviewId),
	LegalFactPropositionId UNIQUEIDENTIFIER NULL REFERENCES POLOXI.Legal_MatterFactProposition(LegalFactPropositionId),
	TenantId UNIQUEIDENTIFIER NOT NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NULL,
	ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0
);

IF OBJECT_ID(N'POLOXI.Legal_EvidenceSavedView',N'U') IS NULL
CREATE TABLE POLOXI.Legal_EvidenceSavedView (
	SavedViewId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(),
	DecisionMatterId UNIQUEIDENTIFIER NOT NULL REFERENCES POLOXI.Legal_DecisionMatter(DecisionMatterId),
	OwnerUserId UNIQUEIDENTIFIER NOT NULL, Name NVARCHAR(160) NOT NULL, ViewCode NVARCHAR(60) NOT NULL,
	SearchTerm NVARCHAR(500) NULL, FilterCode NVARCHAR(60) NULL, SelectedDocumentId UNIQUEIDENTIFIER NULL,
	TenantId UNIQUEIDENTIFIER NOT NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NULL,
	ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0
);

IF OBJECT_ID(N'POLOXI.Legal_EvidencePacket',N'U') IS NULL
CREATE TABLE POLOXI.Legal_EvidencePacket (
	PacketId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(),
	DecisionMatterId UNIQUEIDENTIFIER NOT NULL REFERENCES POLOXI.Legal_DecisionMatter(DecisionMatterId),
	Title NVARCHAR(300) NOT NULL, PacketTypeCode NVARCHAR(60) NOT NULL, SubjectName NVARCHAR(300) NULL,
	TenantId UNIQUEIDENTIFIER NOT NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NULL,
	ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0, RowVersion ROWVERSION NOT NULL
);
IF OBJECT_ID(N'POLOXI.Legal_EvidencePacketItem',N'U') IS NULL
CREATE TABLE POLOXI.Legal_EvidencePacketItem (
	PacketItemId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(),
	PacketId UNIQUEIDENTIFIER NOT NULL REFERENCES POLOXI.Legal_EvidencePacket(PacketId),
	PassageReviewId UNIQUEIDENTIFIER NOT NULL REFERENCES POLOXI.Legal_EvidencePassageReview(PassageReviewId),
	ExhibitLabel NVARCHAR(100) NULL, SortOrder INT NOT NULL, Notes NVARCHAR(4000) NULL,
	TenantId UNIQUEIDENTIFIER NOT NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NULL,
	ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0,
	CONSTRAINT UQ_EvidencePacketItem UNIQUE(PacketId,PassageReviewId)
);
IF OBJECT_ID(N'POLOXI.Legal_EvidenceReviewAudit',N'U') IS NULL
CREATE TABLE POLOXI.Legal_EvidenceReviewAudit (
	AuditId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(),
	DecisionMatterId UNIQUEIDENTIFIER NOT NULL REFERENCES POLOXI.Legal_DecisionMatter(DecisionMatterId),
	EntityId UNIQUEIDENTIFIER NOT NULL, ActionCode NVARCHAR(80) NOT NULL, DetailJson NVARCHAR(MAX) NOT NULL CHECK(ISJSON(DetailJson)=1),
	TenantId UNIQUEIDENTIFIER NOT NULL, CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(), CreatedByUserId UNIQUEIDENTIFIER NOT NULL,
	ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL, IsDeleted BIT NOT NULL DEFAULT 0
);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'POLOXI.Legal_EvidenceReviewAudit') AND name=N'IX_EvidenceReviewAudit_Matter')
CREATE INDEX IX_EvidenceReviewAudit_Matter ON POLOXI.Legal_EvidenceReviewAudit(TenantId,DecisionMatterId,CreatedDateUtc);
COMMIT TRANSACTION;
