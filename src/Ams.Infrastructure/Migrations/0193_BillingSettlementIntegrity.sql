SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;

IF COL_LENGTH(N'Billing.AgencyBillPaymentAllocation', N'IdempotencyKey') IS NULL
	ALTER TABLE Billing.AgencyBillPaymentAllocation ADD IdempotencyKey UNIQUEIDENTIFIER NULL;

DECLARE @Table sysname,@Sql nvarchar(max);
DECLARE AuditTables CURSOR LOCAL FAST_FORWARD FOR
	SELECT name FROM sys.tables WHERE schema_id=SCHEMA_ID(N'Billing')
	AND name IN(N'AgencyBillPaymentAllocation',N'PremiumTrustTransaction',N'AgencyBillLateNotice',N'AgencyBillReconciliationLine');
OPEN AuditTables;
FETCH NEXT FROM AuditTables INTO @Table;
WHILE @@FETCH_STATUS=0
BEGIN
	IF COL_LENGTH(N'Billing.'+@Table,N'ModifiedDateUtc') IS NULL
	BEGIN
		SET @Sql=N'ALTER TABLE Billing.'+QUOTENAME(@Table)+N' ADD ModifiedDateUtc DATETIME2 NULL;';
		EXEC(@Sql);
	END;
	IF COL_LENGTH(N'Billing.'+@Table,N'ModifiedByUserId') IS NULL
	BEGIN
		SET @Sql=N'ALTER TABLE Billing.'+QUOTENAME(@Table)+N' ADD ModifiedByUserId UNIQUEIDENTIFIER NULL;';
		EXEC(@Sql);
	END;
	FETCH NEXT FROM AuditTables INTO @Table;
END;
CLOSE AuditTables;
DEALLOCATE AuditTables;

IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'Billing.AgencyBillPaymentAllocation') AND name=N'UX_AgencyBillAllocation_Idempotency')
	EXEC(N'CREATE UNIQUE INDEX UX_AgencyBillAllocation_Idempotency ON Billing.AgencyBillPaymentAllocation(TenantId,IdempotencyKey) WHERE IdempotencyKey IS NOT NULL;');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'Billing.AgencyBillPaymentAllocation') AND name=N'UX_AgencyBillAllocation_Reversal')
	CREATE UNIQUE INDEX UX_AgencyBillAllocation_Reversal ON Billing.AgencyBillPaymentAllocation(TenantId,ReversalOfAllocationId) WHERE ReversalOfAllocationId IS NOT NULL AND IsDeleted=0;

IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'Billing.AgencyBillReceivable') AND name=N'UX_AgencyBillReceivable_Tenant_Id')
	CREATE UNIQUE INDEX UX_AgencyBillReceivable_Tenant_Id ON Billing.AgencyBillReceivable(TenantId,AgencyBillReceivableId);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'Billing.Payment') AND name=N'UX_Payment_Tenant_Id')
	CREATE UNIQUE INDEX UX_Payment_Tenant_Id ON Billing.Payment(TenantId,PaymentId);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'Billing.AgencyBillInstallment') AND name=N'UX_AgencyBillInstallment_Tenant_Receivable_Id')
	CREATE UNIQUE INDEX UX_AgencyBillInstallment_Tenant_Receivable_Id ON Billing.AgencyBillInstallment(TenantId,AgencyBillReceivableId,AgencyBillInstallmentId);
IF NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AgencyBillAllocation_Tenant_Receivable')
	ALTER TABLE Billing.AgencyBillPaymentAllocation WITH CHECK ADD CONSTRAINT FK_AgencyBillAllocation_Tenant_Receivable FOREIGN KEY(TenantId,AgencyBillReceivableId) REFERENCES Billing.AgencyBillReceivable(TenantId,AgencyBillReceivableId);
IF NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AgencyBillAllocation_Tenant_Payment')
	ALTER TABLE Billing.AgencyBillPaymentAllocation WITH CHECK ADD CONSTRAINT FK_AgencyBillAllocation_Tenant_Payment FOREIGN KEY(TenantId,PaymentId) REFERENCES Billing.Payment(TenantId,PaymentId);
IF NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AgencyBillAllocation_Tenant_Installment')
	ALTER TABLE Billing.AgencyBillPaymentAllocation WITH CHECK ADD CONSTRAINT FK_AgencyBillAllocation_Tenant_Installment FOREIGN KEY(TenantId,AgencyBillReceivableId,AgencyBillInstallmentId) REFERENCES Billing.AgencyBillInstallment(TenantId,AgencyBillReceivableId,AgencyBillInstallmentId);
IF NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AgencyBillInstallment_Tenant_Receivable')
	ALTER TABLE Billing.AgencyBillInstallment WITH CHECK ADD CONSTRAINT FK_AgencyBillInstallment_Tenant_Receivable FOREIGN KEY(TenantId,AgencyBillReceivableId) REFERENCES Billing.AgencyBillReceivable(TenantId,AgencyBillReceivableId);
