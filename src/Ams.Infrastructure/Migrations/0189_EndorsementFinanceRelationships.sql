SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO
IF OBJECT_ID(N'Accounting.EndorsementPosting',N'U') IS NULL
BEGIN
	CREATE TABLE Accounting.EndorsementPosting(
		EndorsementPostingId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
		TenantId UNIQUEIDENTIFIER NOT NULL,
		AccountingWorkId UNIQUEIDENTIFIER NOT NULL REFERENCES Policy.PolicyEndorsementAccountingWork(AccountingWorkId),
		EndorsementId UNIQUEIDENTIFIER NOT NULL REFERENCES Policy.PolicyEndorsement(EndorsementId),
		PolicyId UNIQUEIDENTIFIER NOT NULL REFERENCES Submissions.BoundPolicy(PolicyId),
		PolicyTermId UNIQUEIDENTIFIER NOT NULL REFERENCES Policy.PolicyTerm(PolicyTermId),
		InvoiceId UNIQUEIDENTIFIER NULL REFERENCES Billing.Invoice(InvoiceId),
		JournalEntryId UNIQUEIDENTIFIER NOT NULL REFERENCES Finance.JournalEntry(JournalEntryId),
		CurrencyCode NVARCHAR(3) NOT NULL,
		PremiumAmount DECIMAL(18,2) NOT NULL,
		FeeAmount DECIMAL(18,2) NOT NULL,
		TaxAmount DECIMAL(18,2) NOT NULL,
		CommissionAmount DECIMAL(18,2) NOT NULL,
		CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
		CreatedByUserId UNIQUEIDENTIFIER NULL,
		ModifiedDateUtc DATETIME2 NULL,
		ModifiedByUserId UNIQUEIDENTIFIER NULL,
		IsDeleted BIT NOT NULL DEFAULT 0
	);
	CREATE UNIQUE INDEX UX_EndorsementPosting_Work ON Accounting.EndorsementPosting(TenantId,AccountingWorkId);
	CREATE UNIQUE INDEX UX_EndorsementPosting_Journal ON Accounting.EndorsementPosting(TenantId,JournalEntryId);
	CREATE INDEX IX_EndorsementPosting_PolicyTerm ON Accounting.EndorsementPosting(TenantId,PolicyId,PolicyTermId,IsDeleted);
END;
GO
CREATE OR ALTER PROCEDURE Accounting.SynchronizeEndorsementPosting
	@TenantId UNIQUEIDENTIFIER,@AccountingWorkId UNIQUEIDENTIFIER
AS
BEGIN
	SET NOCOUNT ON;
	SET XACT_ABORT ON;
	IF @@TRANCOUNT=0 THROW 52540,N'Endorsement synchronization requires an enclosing transaction.',1;
	IF EXISTS(SELECT 1 FROM Accounting.EndorsementPosting WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AccountingWorkId=@AccountingWorkId) RETURN;
	DECLARE @EndorsementId UNIQUEIDENTIFIER,@PolicyId UNIQUEIDENTIFIER,@TermId UNIQUEIDENTIFIER,@InvoiceId UNIQUEIDENTIFIER,@JournalId UNIQUEIDENTIFIER,
		@Currency NVARCHAR(3),@Premium DECIMAL(18,2),@Fee DECIMAL(18,2),@Tax DECIMAL(18,2),@Commission DECIMAL(18,2),@WorkType NVARCHAR(50),@UserId UNIQUEIDENTIFIER;
	SELECT @EndorsementId=w.EndorsementId,@PolicyId=w.PolicyId,@Currency=w.CurrencyCode,@Premium=w.PremiumAmount,@Fee=w.FeeAmount,@Tax=w.TaxAmount,@WorkType=w.WorkTypeCode,@UserId=w.CreatedByUserId
	FROM Policy.PolicyEndorsementAccountingWork w WITH(UPDLOCK,HOLDLOCK)
	JOIN Policy.PolicyEndorsement e ON e.TenantId=w.TenantId AND e.EndorsementId=w.EndorsementId AND e.PolicyId=w.PolicyId AND e.IsDeleted=0
	WHERE w.TenantId=@TenantId AND w.AccountingWorkId=@AccountingWorkId AND w.IsDeleted=0;
	SELECT @JournalId=JournalEntryId,@TermId=PolicyTermId FROM Finance.JournalEntry WITH(UPDLOCK,HOLDLOCK)
	WHERE TenantId=@TenantId AND SourceEventId=@AccountingWorkId AND PolicyId=@PolicyId AND EntryTypeCode=N'Endorsement' AND StatusCode=N'Posted' AND IsDeleted=0;
	IF @JournalId IS NULL OR @TermId IS NULL THROW 52541,N'A posted endorsement journal linked to a policy term is required.',1;
	IF NOT EXISTS(SELECT 1 FROM Accounting.PolicyAccountingState WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND PolicyTermId=@TermId AND CurrencyCode=@Currency AND IsDeleted=0)
		THROW 52542,N'Endorsement currency and policy accounting term must match.',1;
	SELECT @InvoiceId=InvoiceId FROM Billing.Invoice WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND SourceEventId=@AccountingWorkId AND PolicyId=@PolicyId AND IsDeleted=0;
	IF @InvoiceId IS NOT NULL AND EXISTS(SELECT 1 FROM Billing.Invoice WHERE TenantId=@TenantId AND InvoiceId=@InvoiceId AND (CurrencyCode<>@Currency OR (PolicyTermId IS NOT NULL AND PolicyTermId<>@TermId)))
		THROW 52543,N'Endorsement invoice currency and term must match the journal.',1;
	SELECT @Commission=COALESCE(SUM(CreditAmount-DebitAmount),0) FROM Finance.JournalEntryLine
	WHERE TenantId=@TenantId AND JournalEntryId=@JournalId AND AccountingCategoryCode=N'CommissionRevenue';
	UPDATE Billing.Invoice SET PolicyTermId=@TermId,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND InvoiceId=@InvoiceId AND IsDeleted=0;
	UPDATE Billing.InvoiceLine SET PolicyTermId=@TermId WHERE TenantId=@TenantId AND InvoiceId=@InvoiceId AND IsDeleted=0;
	INSERT Accounting.EndorsementPosting(EndorsementPostingId,TenantId,AccountingWorkId,EndorsementId,PolicyId,PolicyTermId,InvoiceId,JournalEntryId,CurrencyCode,PremiumAmount,FeeAmount,TaxAmount,CommissionAmount,CreatedByUserId)
	VALUES(NEWID(),@TenantId,@AccountingWorkId,@EndorsementId,@PolicyId,@TermId,@InvoiceId,@JournalId,@Currency,CASE WHEN @WorkType=N'CommissionOnly' THEN 0 ELSE @Premium END,CASE WHEN @WorkType=N'CommissionOnly' THEN 0 ELSE @Fee END,CASE WHEN @WorkType=N'CommissionOnly' THEN 0 ELSE @Tax END,@Commission,@UserId);
	UPDATE s SET PremiumAmount=s.PremiumAmount+CASE WHEN @WorkType=N'CommissionOnly' THEN 0 ELSE @Premium END,
		FeeAmount=s.FeeAmount+CASE WHEN @WorkType=N'CommissionOnly' THEN 0 ELSE @Fee END,
		TaxAmount=s.TaxAmount+CASE WHEN @WorkType=N'CommissionOnly' THEN 0 ELSE @Tax END,
		CommissionAmount=s.CommissionAmount+@Commission,
		InvoiceAmount=COALESCE((SELECT SUM(i.TotalAmount) FROM Billing.Invoice i WHERE i.TenantId=s.TenantId AND i.PolicyId=s.PolicyId AND i.PolicyTermId=s.PolicyTermId AND i.CurrencyCode=s.CurrencyCode AND i.IsDeleted=0),0),
		OutstandingBalance=COALESCE((SELECT SUM(i.BalanceAmount) FROM Billing.Invoice i WHERE i.TenantId=s.TenantId AND i.PolicyId=s.PolicyId AND i.PolicyTermId=s.PolicyTermId AND i.CurrencyCode=s.CurrencyCode AND i.IsDeleted=0),0),
		CarrierPayableAmount=COALESCE((SELECT SUM(p.PayableAmount) FROM Accounting.CarrierPayable p WHERE p.TenantId=s.TenantId AND p.PolicyId=s.PolicyId AND p.PolicyTermId=s.PolicyTermId AND p.CurrencyCode=s.CurrencyCode AND p.IsDeleted=0),0),
		ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId
	FROM Accounting.PolicyAccountingState s WHERE s.TenantId=@TenantId AND s.PolicyId=@PolicyId AND s.PolicyTermId=@TermId AND s.IsDeleted=0;
END;
GO
