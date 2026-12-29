SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO
IF COL_LENGTH(N'Commission.CommissionPayoutStatement', N'ModifiedDateUtc') IS NULL
	ALTER TABLE Commission.CommissionPayoutStatement ADD ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL;
IF COL_LENGTH(N'Commission.CommissionTransaction', N'ModifiedDateUtc') IS NULL
	ALTER TABLE Commission.CommissionTransaction ADD ModifiedDateUtc DATETIME2 NULL, ModifiedByUserId UNIQUEIDENTIFIER NULL;
GO
IF OBJECT_ID(N'Commission.CommissionPayoutStatementItem', N'U') IS NULL
BEGIN
	CREATE TABLE Commission.CommissionPayoutStatementItem (
		StatementItemId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
		TenantId UNIQUEIDENTIFIER NOT NULL,
		StatementId UNIQUEIDENTIFIER NOT NULL REFERENCES Commission.CommissionPayoutStatement(StatementId),
		TransactionId UNIQUEIDENTIFIER NULL REFERENCES Commission.CommissionTransaction(TransactionId),
		CommissionPayableId UNIQUEIDENTIFIER NULL REFERENCES Commission.CommissionPayable(CommissionPayableId),
		ClawbackId UNIQUEIDENTIFIER NULL REFERENCES Commission.CommissionClawback(CommissionClawbackId),
		GrossAmount DECIMAL(18,2) NOT NULL,
		ClawbackAmount DECIMAL(18,2) NOT NULL,
		NetAmount DECIMAL(18,2) NOT NULL,
		CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
		CreatedByUserId UNIQUEIDENTIFIER NULL,
		ModifiedDateUtc DATETIME2 NULL,
		ModifiedByUserId UNIQUEIDENTIFIER NULL,
		IsDeleted BIT NOT NULL DEFAULT 0,
		CONSTRAINT CK_CommissionStatementItem_Source CHECK ((CASE WHEN TransactionId IS NULL THEN 0 ELSE 1 END + CASE WHEN CommissionPayableId IS NULL THEN 0 ELSE 1 END + CASE WHEN ClawbackId IS NULL THEN 0 ELSE 1 END)=1),
		CONSTRAINT CK_CommissionStatementItem_Amounts CHECK (GrossAmount>=0 AND ClawbackAmount>=0 AND NetAmount=GrossAmount-ClawbackAmount)
	);
	CREATE INDEX IX_CommissionStatementItem_Statement ON Commission.CommissionPayoutStatementItem(TenantId,StatementId,IsDeleted);
	CREATE UNIQUE INDEX UX_CommissionStatementItem_Transaction ON Commission.CommissionPayoutStatementItem(TenantId,TransactionId) WHERE TransactionId IS NOT NULL AND IsDeleted=0;
	CREATE UNIQUE INDEX UX_CommissionStatementItem_Payable ON Commission.CommissionPayoutStatementItem(TenantId,CommissionPayableId) WHERE CommissionPayableId IS NOT NULL AND IsDeleted=0;
	CREATE UNIQUE INDEX UX_CommissionStatementItem_Clawback ON Commission.CommissionPayoutStatementItem(TenantId,ClawbackId) WHERE ClawbackId IS NOT NULL AND IsDeleted=0;
END;
GO
INSERT Commission.CommissionAccountingOption(CommissionAccountingOptionId,TenantId,OptionGroupCode,OptionCode,DisplayName,IsDefault,IsActive,SortOrder,CreatedDateUtc,IsDeleted)
SELECT NEWID(),t.TenantId,o.GroupCode,o.Code,o.Code,0,1,o.SortOrder,SYSUTCDATETIME(),0
FROM Core.Tenant t CROSS JOIN (VALUES
	(N'TransactionStatus',N'Pending',10),(N'TransactionStatus',N'Earned',20),(N'TransactionStatus',N'Approved',30),(N'TransactionStatus',N'Paid',40),(N'TransactionStatus',N'Reversed',50),
	(N'AccrualStatus',N'Pending',10),(N'AccrualStatus',N'Posted',20),(N'AccrualStatus',N'Reversed',30),(N'AccrualStatus',N'Settled',40),
	(N'StatementStatus',N'Draft',10),(N'StatementStatus',N'Issued',20),
	(N'PayoutStatus',N'Draft',10),(N'PayoutStatus',N'Approved',20),(N'PayoutStatus',N'Processed',30),(N'PayoutStatus',N'Failed',40)
) o(GroupCode,Code,SortOrder)
WHERE NOT EXISTS(SELECT 1 FROM Commission.CommissionAccountingOption x WHERE x.TenantId=t.TenantId AND x.OptionGroupCode=o.GroupCode AND x.OptionCode=o.Code AND x.IsDeleted=0);
GO
CREATE OR ALTER PROCEDURE Commission.GeneratePayoutStatements
	@TenantId UNIQUEIDENTIFIER,
	@PayPeriodStart DATE,
	@PayPeriodEnd DATE,
	@PayeeId UNIQUEIDENTIFIER=NULL,
	@CurrencyCode NVARCHAR(3),
	@CreatedByUserId UNIQUEIDENTIFIER=NULL
AS
BEGIN
	SET NOCOUNT ON;
	SET XACT_ABORT ON;
	IF @TenantId IS NULL OR @TenantId='00000000-0000-0000-0000-000000000000' OR @PayPeriodStart>@PayPeriodEnd
		THROW 51000,N'A tenant and valid pay period are required.',1;
	IF NOT EXISTS(SELECT 1 FROM Master.Currency WHERE CurrencyCode=@CurrencyCode AND IsActive=1)
		THROW 51000,N'Select an active database currency.',1;
	BEGIN TRY
		BEGIN TRAN;
		DECLARE @LockResult INT;
		DECLARE @LockName NVARCHAR(255)=CONCAT(N'CommissionStatements:',CONVERT(NVARCHAR(36),@TenantId));
		EXEC @LockResult=sys.sp_getapplock @Resource=@LockName,@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=10000;
		IF @LockResult<0 THROW 51000,N'Another statement generation is in progress. Retry shortly.',1;
		DECLARE @Source TABLE(PayeeId UNIQUEIDENTIFIER,TransactionId UNIQUEIDENTIFIER NULL,CommissionPayableId UNIQUEIDENTIFIER NULL,ClawbackId UNIQUEIDENTIFIER NULL,GrossAmount DECIMAL(18,2),ClawbackAmount DECIMAL(18,2),NetAmount DECIMAL(18,2));
		INSERT @Source
		SELECT p.PayeeId,NULL,p.CommissionPayableId,NULL,CASE WHEN p.NetPayableAmount>0 THEN p.NetPayableAmount ELSE 0 END,CASE WHEN p.NetPayableAmount<0 THEN -p.NetPayableAmount ELSE 0 END,p.NetPayableAmount
		FROM Commission.CommissionPayable p
		JOIN Commission.CommissionPayee payee ON payee.TenantId=p.TenantId AND payee.PayeeId=p.PayeeId AND payee.IsDeleted=0 AND payee.StatusCode=N'Active'
		WHERE p.TenantId=@TenantId AND p.IsDeleted=0 AND p.StatusCode=N'Approved' AND p.PaidDateUtc IS NULL AND p.PayoutBatchId IS NULL
			AND p.CurrencyCode=@CurrencyCode AND p.AccountingDate BETWEEN @PayPeriodStart AND @PayPeriodEnd AND (@PayeeId IS NULL OR p.PayeeId=@PayeeId)
			AND NOT EXISTS(SELECT 1 FROM Commission.CommissionPayoutStatementItem i WHERE i.TenantId=p.TenantId AND i.CommissionPayableId=p.CommissionPayableId AND i.IsDeleted=0);
		INSERT @Source
		SELECT t.PayeeId,t.TransactionId,NULL,NULL,t.CommissionAmount,0,t.CommissionAmount
		FROM Commission.CommissionTransaction t
		JOIN Commission.CommissionPayee payee ON payee.TenantId=t.TenantId AND payee.PayeeId=t.PayeeId AND payee.IsDeleted=0 AND payee.StatusCode=N'Active' AND payee.CurrencyCode=@CurrencyCode
		WHERE t.TenantId=@TenantId AND t.IsDeleted=0 AND t.StatusCode IN(N'Earned',N'Approved') AND t.PayoutId IS NULL AND t.CommissionAmount>0
			AND t.TransactionDate BETWEEN @PayPeriodStart AND @PayPeriodEnd AND (@PayeeId IS NULL OR t.PayeeId=@PayeeId)
			AND NOT EXISTS(SELECT 1 FROM Commission.CommissionPayable p WHERE p.TenantId=t.TenantId AND p.CommissionTransactionId=t.TransactionId AND p.IsDeleted=0)
			AND NOT EXISTS(SELECT 1 FROM Commission.CommissionPayoutStatementItem i WHERE i.TenantId=t.TenantId AND i.TransactionId=t.TransactionId AND i.IsDeleted=0);
		INSERT @Source
		SELECT c.PayeeId,NULL,NULL,c.CommissionClawbackId,0,c.Amount,-c.Amount
		FROM Commission.CommissionClawback c
		JOIN Commission.CommissionTransaction t ON t.TenantId=c.TenantId AND t.TransactionId=c.OriginalTransactionId AND t.PayeeId=c.PayeeId AND t.IsDeleted=0
		JOIN Commission.CommissionPayee payee ON payee.TenantId=c.TenantId AND payee.PayeeId=c.PayeeId AND payee.IsDeleted=0 AND payee.CurrencyCode=@CurrencyCode
		WHERE c.TenantId=@TenantId AND c.IsDeleted=0 AND c.StatusCode=N'Approved' AND c.Amount>0 AND c.ClawbackDate BETWEEN @PayPeriodStart AND @PayPeriodEnd AND (@PayeeId IS NULL OR c.PayeeId=@PayeeId)
			AND NOT EXISTS(SELECT 1 FROM Commission.CommissionPayable p WHERE p.TenantId=c.TenantId AND p.ClawbackId=c.ClawbackId AND p.IsDeleted=0)
			AND NOT EXISTS(SELECT 1 FROM Commission.CommissionPayoutStatementItem i WHERE i.TenantId=c.TenantId AND i.ClawbackId=c.CommissionClawbackId AND i.IsDeleted=0);
		DECLARE @Statements TABLE(StatementId UNIQUEIDENTIFIER,PayeeId UNIQUEIDENTIFIER,GrossAmount DECIMAL(18,2),ClawbackAmount DECIMAL(18,2),NetAmount DECIMAL(18,2));
		INSERT @Statements SELECT NEWID(),PayeeId,SUM(GrossAmount),SUM(ClawbackAmount),SUM(NetAmount) FROM @Source GROUP BY PayeeId HAVING SUM(NetAmount)>0;
		IF EXISTS(SELECT 1 FROM @Statements)
		BEGIN
			DECLARE @BatchId UNIQUEIDENTIFIER=NEWID();
			INSERT Commission.CommissionPayoutBatch(PayoutBatchId,TenantId,BatchReference,PayPeriodStart,PayPeriodEnd,TotalAmount,PayoutCount,CurrencyCode,StatusCode,CreatedDateUtc,CreatedByUserId,IsDeleted)
			SELECT @BatchId,@TenantId,CONCAT(N'PAY-',CONVERT(NVARCHAR(8),@PayPeriodEnd,112),N'-',LEFT(CONVERT(NVARCHAR(36),@BatchId),8)),@PayPeriodStart,@PayPeriodEnd,SUM(NetAmount),COUNT(1),@CurrencyCode,N'Draft',SYSUTCDATETIME(),@CreatedByUserId,0 FROM @Statements;
			INSERT Commission.CommissionPayoutStatement(StatementId,TenantId,PayeeId,PayoutBatchId,StatementDate,GrossEarnings,TotalClawbacks,NetPayout,CurrencyCode,StatusCode,CreatedDateUtc,CreatedByUserId,IsDeleted)
			SELECT StatementId,@TenantId,PayeeId,@BatchId,@PayPeriodEnd,GrossAmount,ClawbackAmount,NetAmount,@CurrencyCode,N'Draft',SYSUTCDATETIME(),@CreatedByUserId,0 FROM @Statements;
			INSERT Commission.CommissionPayoutStatementItem(StatementItemId,TenantId,StatementId,TransactionId,CommissionPayableId,ClawbackId,GrossAmount,ClawbackAmount,NetAmount,CreatedDateUtc,CreatedByUserId,IsDeleted)
			SELECT NEWID(),@TenantId,s.StatementId,i.TransactionId,i.CommissionPayableId,i.ClawbackId,i.GrossAmount,i.ClawbackAmount,i.NetAmount,SYSUTCDATETIME(),@CreatedByUserId,0 FROM @Source i JOIN @Statements s ON s.PayeeId=i.PayeeId;
			UPDATE p SET PayoutBatchId=@BatchId,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@CreatedByUserId FROM Commission.CommissionPayable p JOIN @Source i ON i.CommissionPayableId=p.CommissionPayableId JOIN @Statements s ON s.PayeeId=i.PayeeId WHERE p.TenantId=@TenantId;
			INSERT Commission.CommissionAccountingAuditEvent(CommissionAccountingAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,ActorUserId,CreatedDateUtc)
			SELECT NEWID(),@TenantId,N'PayoutStatement',StatementId,N'Generated',N'Draft statement generated from persisted earned transactions and approved payables/clawbacks.',@CreatedByUserId,SYSUTCDATETIME() FROM @Statements;
		END;
		COMMIT;
		SELECT StatementId FROM @Statements;
	END TRY
	BEGIN CATCH
		IF @@TRANCOUNT>0 ROLLBACK;
		THROW;
	END CATCH;
END;
GO
