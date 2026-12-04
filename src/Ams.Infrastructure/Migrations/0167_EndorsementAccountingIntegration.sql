SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
IF OBJECT_ID(N'Billing.EndorsementCredit',N'U') IS NULL
BEGIN
	CREATE TABLE Billing.EndorsementCredit(
		CreditId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
		TenantId UNIQUEIDENTIFIER NOT NULL,
		SourceEventId UNIQUEIDENTIFIER NOT NULL,
		EndorsementId UNIQUEIDENTIFIER NOT NULL,
		PolicyId UNIQUEIDENTIFIER NOT NULL,
		AccountId UNIQUEIDENTIFIER NOT NULL,
		InvoiceId UNIQUEIDENTIFIER NULL,
		JournalEntryId UNIQUEIDENTIFIER NOT NULL,
		CurrencyCode NVARCHAR(3) NOT NULL,
		OriginalAmount DECIMAL(18,2) NOT NULL,
		AppliedAmount DECIMAL(18,2) NOT NULL DEFAULT 0,
		BalanceAmount AS (OriginalAmount-AppliedAmount) PERSISTED,
		CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
		CreatedByUserId UNIQUEIDENTIFIER NULL,
		ModifiedDateUtc DATETIME2 NULL,
		ModifiedByUserId UNIQUEIDENTIFIER NULL,
		IsDeleted BIT NOT NULL DEFAULT 0,
		CONSTRAINT CK_EndorsementCredit_Amount CHECK(OriginalAmount>0 AND AppliedAmount>=0 AND AppliedAmount<=OriginalAmount),
		CONSTRAINT FK_EndorsementCredit_Endorsement FOREIGN KEY(EndorsementId) REFERENCES Policy.PolicyEndorsement(EndorsementId),
		CONSTRAINT FK_EndorsementCredit_Journal FOREIGN KEY(JournalEntryId) REFERENCES Finance.JournalEntry(JournalEntryId),
		CONSTRAINT FK_EndorsementCredit_Invoice FOREIGN KEY(InvoiceId) REFERENCES Billing.Invoice(InvoiceId)
	);
	CREATE UNIQUE INDEX UX_EndorsementCredit_Source ON Billing.EndorsementCredit(TenantId,SourceEventId) WHERE IsDeleted=0;
	CREATE INDEX IX_EndorsementCredit_Account ON Billing.EndorsementCredit(TenantId,AccountId,IsDeleted);
END;
IF OBJECT_ID(N'Billing.EndorsementCreditAllocation',N'U') IS NULL
BEGIN
	CREATE TABLE Billing.EndorsementCreditAllocation(
		AllocationId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
		TenantId UNIQUEIDENTIFIER NOT NULL,
		CreditId UNIQUEIDENTIFIER NOT NULL,
		AgencyBillReceivableId UNIQUEIDENTIFIER NOT NULL,
		AgencyBillInstallmentId UNIQUEIDENTIFIER NOT NULL,
		Amount DECIMAL(18,2) NOT NULL CHECK(Amount>0),
		JournalEntryId UNIQUEIDENTIFIER NOT NULL,
		ReversalJournalEntryId UNIQUEIDENTIFIER NULL,
		Notes NVARCHAR(1000) NULL,
		CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
		CreatedByUserId UNIQUEIDENTIFIER NULL,
		ModifiedDateUtc DATETIME2 NULL,
		ModifiedByUserId UNIQUEIDENTIFIER NULL,
		IsDeleted BIT NOT NULL DEFAULT 0,
		CONSTRAINT FK_EndorsementCreditAllocation_Credit FOREIGN KEY(CreditId) REFERENCES Billing.EndorsementCredit(CreditId),
		CONSTRAINT FK_EndorsementCreditAllocation_Receivable FOREIGN KEY(AgencyBillReceivableId) REFERENCES Billing.AgencyBillReceivable(AgencyBillReceivableId),
		CONSTRAINT FK_EndorsementCreditAllocation_Installment FOREIGN KEY(AgencyBillInstallmentId) REFERENCES Billing.AgencyBillInstallment(AgencyBillInstallmentId),
		CONSTRAINT FK_EndorsementCreditAllocation_Journal FOREIGN KEY(JournalEntryId) REFERENCES Finance.JournalEntry(JournalEntryId),
		CONSTRAINT FK_EndorsementCreditAllocation_Reversal FOREIGN KEY(ReversalJournalEntryId) REFERENCES Finance.JournalEntry(JournalEntryId)
	);
	CREATE INDEX IX_EndorsementCreditAllocation_Credit ON Billing.EndorsementCreditAllocation(TenantId,CreditId,IsDeleted);
END;
DECLARE @Tenants TABLE(TenantId UNIQUEIDENTIFIER PRIMARY KEY);
INSERT @Tenants SELECT TenantId FROM Core.Tenant WHERE IsDeleted=0;
INSERT Finance.GLAccount(GLAccountId,TenantId,AccountCode,AccountName,AccountTypeCode,Description,IsActive,IsDeleted,CreatedDateUtc)
SELECT NEWID(),t.TenantId,N'2300',N'Unapplied Insured Credits',N'Liability',N'Return premium held for explicit insured credit allocation.',1,0,SYSUTCDATETIME()
FROM @Tenants t WHERE NOT EXISTS(SELECT 1 FROM Finance.GLAccount a WHERE a.TenantId=t.TenantId AND a.AccountCode=N'2300' AND a.IsDeleted=0);
INSERT Accounting.PolicyAccountingOption(PolicyAccountingOptionId,TenantId,OptionGroupCode,OptionCode,DisplayName,Description,TextValue,NumericValue,IsDefault,IsActive,SortOrder,CreatedDateUtc,IsDeleted)
SELECT NEWID(),t.TenantId,v.GroupCode,v.Code,v.Name,v.Description,v.TextValue,NULL,v.IsDefault,1,v.SortOrder,SYSUTCDATETIME(),0
FROM @Tenants t CROSS JOIN (VALUES
(N'GLAccount',N'UnappliedCredit',N'Unapplied insured credits',N'Liability account for unapplied return premium.',N'2300',CONVERT(bit,1),80),
(N'EndorsementDirectBill',N'CommissionOnly',N'Carrier bills premium; agency posts commission',N'No agency premium invoice, credit or receivable.',NULL,CONVERT(bit,1),10),
(N'EndorsementDirectBill',N'AgencyBill',N'Agency handles endorsement billing',N'Agency invoices additional premium and holds return premium credits.',NULL,CONVERT(bit,0),20)
)v(GroupCode,Code,Name,Description,TextValue,IsDefault,SortOrder)
WHERE NOT EXISTS(SELECT 1 FROM Accounting.PolicyAccountingOption o WHERE o.TenantId=t.TenantId AND o.OptionGroupCode=v.GroupCode AND o.OptionCode=v.Code AND o.IsDeleted=0);
INSERT Finance.ChartOfAccount(ChartOfAccountId,TenantId,AccountCode,AccountName,AccountTypeCode,IsPostable,IsActive,CreatedDateUtc,IsDeleted)
SELECT NEWID(),a.TenantId,a.AccountCode,a.AccountName,a.AccountTypeCode,1,a.IsActive,SYSUTCDATETIME(),0
FROM Finance.GLAccount a WHERE a.IsDeleted=0 AND NOT EXISTS(SELECT 1 FROM Finance.ChartOfAccount c WHERE c.TenantId=a.TenantId AND c.AccountCode=a.AccountCode AND c.IsDeleted=0);
GO
CREATE OR ALTER PROCEDURE Accounting.PostEndorsement
	@TenantId UNIQUEIDENTIFIER,@AccountingWorkId UNIQUEIDENTIFIER,@EndorsementId UNIQUEIDENTIFIER,@PolicyId UNIQUEIDENTIFIER,
	@InvoiceId UNIQUEIDENTIFIER=NULL,@CurrencyCode NVARCHAR(3),@PremiumAmount DECIMAL(18,2),@FeeAmount DECIMAL(18,2),@TaxAmount DECIMAL(18,2),@TotalAmount DECIMAL(18,2),@WorkTypeCode NVARCHAR(50)
AS
BEGIN
	SET NOCOUNT ON; SET ARITHABORT ON;
	IF @@TRANCOUNT=0 THROW 52520,N'Endorsement posting requires an enclosing transaction.',1;
	IF EXISTS(SELECT 1 FROM Finance.JournalEntry WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND SourceEventId=@AccountingWorkId AND EntryTypeCode=N'Endorsement' AND IsDeleted=0) RETURN;
	DECLARE @AccountId UNIQUEIDENTIFIER,@CarrierId UNIQUEIDENTIFIER,@TermId UNIQUEIDENTIFIER,@Billing NVARCHAR(50),@Commission DECIMAL(18,2),@Rate DECIMAL(18,4),@Impact NVARCHAR(100),@Now DATETIME2=SYSUTCDATETIME(),@Date DATE=CONVERT(date,SYSUTCDATETIME());
	SELECT @AccountId=p.AccountId,@CarrierId=p.CarrierId FROM Submissions.BoundPolicy p WHERE p.TenantId=@TenantId AND p.PolicyId=@PolicyId AND p.IsDeleted=0;
	SELECT @TermId=s.PolicyTermId,@Billing=s.BillingTypeCode,@Rate=s.CommissionRatePct FROM Accounting.PolicyAccountingState s WITH(UPDLOCK,HOLDLOCK) WHERE s.TenantId=@TenantId AND s.PolicyId=@PolicyId AND s.IsDeleted=0;
	SELECT @Impact=CommissionImpactCode FROM Policy.PolicyEndorsement WHERE TenantId=@TenantId AND EndorsementId=@EndorsementId AND PolicyId=@PolicyId AND IsDeleted=0;
	IF @AccountId IS NULL OR @Billing IS NULL OR @Impact IS NULL THROW 52521,N'Policy accounting state and endorsement must exist before posting.',1;
	IF @Billing=N'DirectBill'
	BEGIN
		IF (SELECT COUNT(*) FROM Accounting.PolicyAccountingOption WHERE TenantId=@TenantId AND OptionGroupCode=N'EndorsementDirectBill' AND IsDefault=1 AND IsActive=1 AND IsDeleted=0)<>1 THROW 52522,N'Select exactly one direct-bill endorsement treatment in accounting settings.',1;
		IF EXISTS(SELECT 1 FROM Accounting.PolicyAccountingOption WHERE TenantId=@TenantId AND OptionGroupCode=N'EndorsementDirectBill' AND OptionCode=N'AgencyBill' AND IsDefault=1 AND IsActive=1 AND IsDeleted=0) SET @Billing=N'AgencyBill';
	END;
	IF @TotalAmount<>@PremiumAmount+@FeeAmount+@TaxAmount THROW 52523,N'Endorsement component amounts do not equal the total.',1;
	SET @Commission=CASE WHEN @Impact=N'NoCommissionImpact' THEN 0 ELSE ROUND(@PremiumAmount*COALESCE(@Rate,0)/100,2) END;
	DECLARE @Lines TABLE(Category NVARCHAR(80),SignedDebit DECIMAL(18,2),GLAccountId UNIQUEIDENTIFIER NULL);
	IF @Billing=N'AgencyBill' AND @WorkTypeCode<>N'CommissionOnly'
		INSERT @Lines(Category,SignedDebit) VALUES(CASE WHEN @TotalAmount<0 THEN N'UnappliedCredit' ELSE N'AccountsReceivable' END,@TotalAmount),(N'PremiumPayable',-(@PremiumAmount-@Commission)),(N'CommissionRevenue',-@Commission),(N'AgencyFeeRevenue',-@FeeAmount),(N'PremiumTaxPayable',-@TaxAmount);
	ELSE
		INSERT @Lines(Category,SignedDebit) VALUES(N'CommissionReceivable',@Commission),(N'CommissionRevenue',-@Commission);
	UPDATE l SET GLAccountId=a.ChartOfAccountId FROM @Lines l JOIN Accounting.PolicyAccountingOption o ON o.TenantId=@TenantId AND o.OptionGroupCode=N'GLAccount' AND o.OptionCode=l.Category AND o.IsActive=1 AND o.IsDeleted=0 JOIN Finance.ChartOfAccount a ON a.TenantId=@TenantId AND a.AccountCode=o.TextValue AND a.IsActive=1 AND a.IsPostable=1 AND a.IsDeleted=0;
	IF EXISTS(SELECT 1 FROM @Lines WHERE SignedDebit<>0 AND GLAccountId IS NULL) THROW 52524,N'Required endorsement GL mapping is missing.',1;
	IF (SELECT SUM(SignedDebit) FROM @Lines)<>0 THROW 52525,N'Endorsement journal is not balanced.',1;
	DECLARE @Journal UNIQUEIDENTIFIER=NEWID(),@Debit DECIMAL(18,2)=(SELECT COALESCE(SUM(CASE WHEN SignedDebit>0 THEN SignedDebit ELSE 0 END),0) FROM @Lines);
	INSERT Finance.JournalEntry(JournalEntryId,TenantId,EntryNumber,EntryDate,Description,TotalDebit,TotalCredit,StatusCode,CreatedDateUtc,IsDeleted,PolicyId,PolicyTermId,SourceEventId,EntryTypeCode)
	VALUES(@Journal,@TenantId,CONCAT(N'JE-END-',REPLACE(CONVERT(nvarchar(36),@AccountingWorkId),N'-',N'')),@Date,N'Endorsement premium and commission accounting',@Debit,@Debit,N'Posted',@Now,0,@PolicyId,@TermId,@AccountingWorkId,N'Endorsement');
	INSERT Finance.JournalEntryLine(JournalEntryLineId,JournalEntryId,ChartOfAccountId,DebitAmount,CreditAmount,Memo,[LineNo],TenantId,PolicyId,AccountingCategoryCode)
	SELECT NEWID(),@Journal,GLAccountId,CASE WHEN SignedDebit>0 THEN SignedDebit ELSE 0 END,CASE WHEN SignedDebit<0 THEN -SignedDebit ELSE 0 END,Category,ROW_NUMBER() OVER(ORDER BY Category),@TenantId,@PolicyId,Category FROM @Lines WHERE SignedDebit<>0;
	IF @Billing=N'AgencyBill' AND @WorkTypeCode<>N'CommissionOnly'
	BEGIN
		IF @InvoiceId IS NULL THROW 52526,N'Agency-bill endorsement invoice is required.',1;
		IF @TotalAmount<0
			INSERT Billing.EndorsementCredit(CreditId,TenantId,SourceEventId,EndorsementId,PolicyId,AccountId,InvoiceId,JournalEntryId,CurrencyCode,OriginalAmount,CreatedDateUtc,IsDeleted)
			VALUES(NEWID(),@TenantId,@AccountingWorkId,@EndorsementId,@PolicyId,@AccountId,@InvoiceId,@Journal,@CurrencyCode,-@TotalAmount,@Now,0);
		IF @TotalAmount>0
		BEGIN
			DECLARE @Receivable UNIQUEIDENTIFIER,@Due DATE,@Count INT,@Grace INT;
			SELECT @Due=DueDate FROM Billing.Invoice WHERE TenantId=@TenantId AND InvoiceId=@InvoiceId AND IsDeleted=0;
			SELECT @Count=CONVERT(int,MAX(CASE WHEN OptionCode=N'DefaultCount' THEN NumericValue END)),@Grace=CONVERT(int,MAX(CASE WHEN OptionCode=N'GraceDays' THEN NumericValue END)) FROM Accounting.PolicyAccountingOption WHERE TenantId=@TenantId AND OptionGroupCode=N'Installment' AND IsActive=1 AND IsDeleted=0;
			IF @Count IS NULL OR @Count<1 OR @Count>120 OR @Grace IS NULL OR @Grace<0 THROW 52527,N'Configure a valid installment count and grace period.',1;
			SET @Count=CASE WHEN @TotalAmount*100<@Count THEN CONVERT(int,@TotalAmount*100) ELSE @Count END;
			SELECT @Receivable=AgencyBillReceivableId FROM Billing.AgencyBillReceivable WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND SourceInvoiceId=@InvoiceId AND IsDeleted=0;
			IF @Receivable IS NULL
			BEGIN
				SET @Receivable=NEWID();
				INSERT Billing.AgencyBillReceivable(AgencyBillReceivableId,TenantId,ReceivableNumber,SourceTypeCode,SourceInvoiceId,PolicyId,PolicyTermId,AccountId,CarrierId,BillingTypeCode,CurrencyCode,TransactionDate,DueDate,OriginalAmount,AllocatedAmount,AdjustedAmount,StatusCode,DelinquencyStageCode,CreatedDateUtc,IsDeleted,SourceEventId)
				VALUES(@Receivable,@TenantId,CONCAT(N'AR-END-',REPLACE(CONVERT(nvarchar(36),@AccountingWorkId),N'-',N'')),N'PolicyEndorsement',@InvoiceId,@PolicyId,@TermId,@AccountId,@CarrierId,N'AgencyBill',@CurrencyCode,@Date,@Due,@TotalAmount,0,0,N'Open',N'Current',@Now,0,@AccountingWorkId);
				;WITH n AS(SELECT 1 i UNION ALL SELECT i+1 FROM n WHERE i<@Count)
				INSERT Billing.AgencyBillInstallment(AgencyBillInstallmentId,TenantId,AgencyBillReceivableId,InstallmentNumber,DueDate,InstallmentAmount,AllocatedAmount,StatusCode,GraceDate,CreatedDateUtc,IsDeleted)
				SELECT NEWID(),@TenantId,@Receivable,i,DATEADD(month,i-1,@Due),CASE WHEN i=@Count THEN @TotalAmount-FLOOR(@TotalAmount*100/@Count)/100*(@Count-1) ELSE FLOOR(@TotalAmount*100/@Count)/100 END,0,N'Scheduled',DATEADD(day,@Grace,DATEADD(month,i-1,@Due)),@Now,0 FROM n OPTION(MAXRECURSION 120);
			END;
		END;
		UPDATE Accounting.CarrierPayable SET PremiumAmount=PremiumAmount+@PremiumAmount,CommissionAmount=CommissionAmount+@Commission,PayableAmount=PayableAmount+@PremiumAmount-@Commission,ModifiedDateUtc=@Now WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND PolicyTermId=@TermId AND IsDeleted=0;
	END;
END;
GO
CREATE OR ALTER PROCEDURE Billing.ApplyEndorsementCredit
	@TenantId UNIQUEIDENTIFIER,@AllocationId UNIQUEIDENTIFIER,@CreditId UNIQUEIDENTIFIER,@InstallmentId UNIQUEIDENTIFIER,@Amount DECIMAL(18,2),@UserId UNIQUEIDENTIFIER=NULL,@Notes NVARCHAR(1000)=NULL,@Reverse BIT=0
AS
BEGIN
	SET NOCOUNT ON; SET ARITHABORT ON; SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN;
	IF @Amount<=0 THROW 52530,N'Credit allocation must be positive.',1;
	DECLARE @Receivable UNIQUEIDENTIFIER,@Invoice UNIQUEIDENTIFIER,@Policy UNIQUEIDENTIFIER,@Account UNIQUEIDENTIFIER,@Currency NVARCHAR(3),@OriginalJournal UNIQUEIDENTIFIER,@Journal UNIQUEIDENTIFIER=NEWID(),@Ar UNIQUEIDENTIFIER,@CreditAccount UNIQUEIDENTIFIER;
	SELECT @Account=AccountId,@Currency=CurrencyCode FROM Billing.EndorsementCredit WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND CreditId=@CreditId AND IsDeleted=0;
	IF @Account IS NULL THROW 52531,N'Credit not found.',1;
	IF @Reverse=1
	BEGIN
		IF EXISTS(SELECT 1 FROM Billing.EndorsementCreditAllocation WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AllocationId=@AllocationId AND CreditId=@CreditId AND IsDeleted=0 AND ReversalJournalEntryId IS NOT NULL) BEGIN COMMIT; RETURN; END;
		SELECT @InstallmentId=AgencyBillInstallmentId,@Amount=Amount,@OriginalJournal=JournalEntryId FROM Billing.EndorsementCreditAllocation WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AllocationId=@AllocationId AND CreditId=@CreditId AND IsDeleted=0 AND ReversalJournalEntryId IS NULL;
		IF @OriginalJournal IS NULL THROW 52532,N'Allocation is missing or already reversed.',1;
	END
	ELSE IF EXISTS(SELECT 1 FROM Billing.EndorsementCreditAllocation WITH(UPDLOCK,HOLDLOCK) WHERE AllocationId=@AllocationId)
	BEGIN
		IF NOT EXISTS(SELECT 1 FROM Billing.EndorsementCreditAllocation WHERE TenantId=@TenantId AND AllocationId=@AllocationId AND CreditId=@CreditId AND AgencyBillInstallmentId=@InstallmentId AND Amount=@Amount AND ReversalJournalEntryId IS NULL AND IsDeleted=0) THROW 52533,N'Allocation request ID has already been used.',1;
		COMMIT; RETURN;
	END;
	SELECT @Receivable=r.AgencyBillReceivableId,@Invoice=r.SourceInvoiceId,@Policy=r.PolicyId FROM Billing.AgencyBillReceivable r WITH(UPDLOCK,HOLDLOCK) JOIN Billing.AgencyBillInstallment i WITH(UPDLOCK,HOLDLOCK) ON i.TenantId=r.TenantId AND i.AgencyBillReceivableId=r.AgencyBillReceivableId
	WHERE r.TenantId=@TenantId AND i.TenantId=@TenantId AND i.AgencyBillInstallmentId=@InstallmentId AND r.AccountId=@Account AND r.CurrencyCode=@Currency AND r.IsDeleted=0 AND i.IsDeleted=0 AND r.BillingTypeCode=N'AgencyBill';
	IF @Receivable IS NULL THROW 52534,N'Select an installment for the same tenant, insured account and currency.',1;
	IF @Reverse=0 AND (NOT EXISTS(SELECT 1 FROM Billing.EndorsementCredit WHERE TenantId=@TenantId AND CreditId=@CreditId AND BalanceAmount>=@Amount) OR NOT EXISTS(SELECT 1 FROM Billing.AgencyBillReceivable WHERE TenantId=@TenantId AND AgencyBillReceivableId=@Receivable AND BalanceAmount>=@Amount) OR NOT EXISTS(SELECT 1 FROM Billing.AgencyBillInstallment WHERE TenantId=@TenantId AND AgencyBillInstallmentId=@InstallmentId AND BalanceAmount>=@Amount) OR NOT EXISTS(SELECT 1 FROM Billing.Invoice WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND InvoiceId=@Invoice AND BalanceAmount>=@Amount AND IsDeleted=0)) THROW 52535,N'Allocation exceeds the available credit, invoice or installment balance.',1;
	IF @Reverse=0
	BEGIN
		SELECT @Ar=a.ChartOfAccountId FROM Accounting.PolicyAccountingOption o JOIN Finance.ChartOfAccount a ON a.TenantId=o.TenantId AND a.AccountCode=o.TextValue AND a.IsActive=1 AND a.IsPostable=1 AND a.IsDeleted=0 WHERE o.TenantId=@TenantId AND o.OptionGroupCode=N'GLAccount' AND o.OptionCode=N'AccountsReceivable' AND o.IsActive=1 AND o.IsDeleted=0;
		SELECT @CreditAccount=l.ChartOfAccountId FROM Billing.EndorsementCredit c JOIN Finance.JournalEntryLine l ON l.TenantId=c.TenantId AND l.JournalEntryId=c.JournalEntryId AND l.AccountingCategoryCode=N'UnappliedCredit' WHERE c.TenantId=@TenantId AND c.CreditId=@CreditId AND c.IsDeleted=0;
		IF @Ar IS NULL OR @CreditAccount IS NULL THROW 52536,N'Credit liability or AR GL mapping is missing.',1;
	END;
	INSERT Finance.JournalEntry(JournalEntryId,TenantId,EntryNumber,EntryDate,Description,TotalDebit,TotalCredit,StatusCode,CreatedDateUtc,CreatedByUserId,IsDeleted,PolicyId,SourceEventId,EntryTypeCode)
	VALUES(@Journal,@TenantId,CONCAT(CASE WHEN @Reverse=1 THEN N'JE-CRR-' ELSE N'JE-CRA-' END,REPLACE(CONVERT(nvarchar(36),@AllocationId),N'-',N'')),CONVERT(date,SYSUTCDATETIME()),@Notes,@Amount,@Amount,N'Posted',SYSUTCDATETIME(),@UserId,0,@Policy,@AllocationId,CASE WHEN @Reverse=1 THEN N'EndorsementCreditReversal' ELSE N'EndorsementCreditApplication' END);
	IF @Reverse=1
		INSERT Finance.JournalEntryLine(JournalEntryLineId,JournalEntryId,ChartOfAccountId,DebitAmount,CreditAmount,Memo,[LineNo],TenantId,PolicyId,AccountingCategoryCode)
		SELECT NEWID(),@Journal,ChartOfAccountId,CreditAmount,DebitAmount,N'Reversal of credit allocation',[LineNo],@TenantId,@Policy,AccountingCategoryCode FROM Finance.JournalEntryLine WHERE TenantId=@TenantId AND JournalEntryId=@OriginalJournal;
	ELSE
		INSERT Finance.JournalEntryLine(JournalEntryLineId,JournalEntryId,ChartOfAccountId,DebitAmount,CreditAmount,Memo,[LineNo],TenantId,PolicyId,AccountingCategoryCode)
		VALUES(NEWID(),@Journal,@CreditAccount,@Amount,0,N'Apply insured credit',1,@TenantId,@Policy,N'UnappliedCredit'),(NEWID(),@Journal,@Ar,0,@Amount,N'Reduce insured receivable',2,@TenantId,@Policy,N'AccountsReceivable');
	DECLARE @Delta DECIMAL(18,2)=CASE WHEN @Reverse=1 THEN -@Amount ELSE @Amount END;
	UPDATE Billing.EndorsementCredit SET AppliedAmount=AppliedAmount+@Delta,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND CreditId=@CreditId;
	UPDATE inv SET BalanceAmount=-c.BalanceAmount,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId FROM Billing.Invoice inv JOIN Billing.EndorsementCredit c ON c.TenantId=inv.TenantId AND c.InvoiceId=inv.InvoiceId WHERE c.TenantId=@TenantId AND c.CreditId=@CreditId AND inv.IsDeleted=0;
	UPDATE Billing.AgencyBillInstallment SET AllocatedAmount=AllocatedAmount+@Delta,StatusCode=CASE WHEN BalanceAmount-@Delta=0 THEN N'Paid' ELSE N'Scheduled' END,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND AgencyBillInstallmentId=@InstallmentId;
	UPDATE Billing.AgencyBillReceivable SET AllocatedAmount=AllocatedAmount+@Delta,StatusCode=CASE WHEN BalanceAmount-@Delta=0 THEN N'Paid' ELSE N'Open' END,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND AgencyBillReceivableId=@Receivable;
	DECLARE @InvoiceStatusId INT,@NewBalance DECIMAL(18,2),@InvoiceTotal DECIMAL(18,2);
	SELECT @NewBalance=BalanceAmount-@Delta,@InvoiceTotal=TotalAmount FROM Billing.Invoice WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND InvoiceId=@Invoice AND IsDeleted=0;
	IF @NewBalance IS NULL THROW 52537,N'Allocation invoice is missing.',1;
	SELECT @InvoiceStatusId=s.StatusCodeId FROM Master.StatusCode s JOIN Master.StatusCategory c ON c.StatusCategoryId=s.StatusCategoryId WHERE c.CategoryCode=N'INVOICE' AND s.IsActive=1 AND s.StatusCode=CASE WHEN @NewBalance=0 THEN N'PAID' WHEN @NewBalance<@InvoiceTotal THEN N'PARTIALLY_PAID' ELSE N'FINALIZED' END;
	IF @InvoiceStatusId IS NULL THROW 52538,N'Configure active invoice lifecycle statuses.',1;
	UPDATE Billing.Invoice SET BalanceAmount=@NewBalance,StatusCode=CASE WHEN @NewBalance=0 THEN N'Paid' ELSE N'Open' END,InvoiceStatusCodeId=@InvoiceStatusId,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND InvoiceId=@Invoice AND IsDeleted=0;
	IF @Reverse=1 UPDATE Billing.EndorsementCreditAllocation SET ReversalJournalEntryId=@Journal,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND AllocationId=@AllocationId;
	ELSE INSERT Billing.EndorsementCreditAllocation(AllocationId,TenantId,CreditId,AgencyBillReceivableId,AgencyBillInstallmentId,Amount,JournalEntryId,Notes,CreatedByUserId) VALUES(@AllocationId,@TenantId,@CreditId,@Receivable,@InstallmentId,@Amount,@Journal,@Notes,@UserId);
	COMMIT;
END;
