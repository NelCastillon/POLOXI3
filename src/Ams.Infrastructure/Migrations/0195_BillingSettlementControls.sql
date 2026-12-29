SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;

DECLARE @Indexes TABLE(TableName sysname, IndexName sysname, Columns nvarchar(500));
INSERT @Indexes VALUES
(N'FinanceCompany',N'UX_FinanceCompany_Tenant_Id',N'TenantId,FinanceCompanyId'),
(N'AgencyBillReconciliation',N'UX_AgencyBillReconciliation_Tenant_Id',N'TenantId,AgencyBillReconciliationId'),
(N'AgencyBillPaymentAllocation',N'UX_AgencyBillAllocation_Tenant_Receivable_Id',N'TenantId,AgencyBillReceivableId,AgencyBillPaymentAllocationId'),
(N'AgencyBillPaymentAllocation',N'UX_AgencyBillAllocation_Tenant_Id',N'TenantId,AgencyBillPaymentAllocationId');
DECLARE @Table sysname,@Name sysname,@Columns nvarchar(500),@Sql nvarchar(max);
DECLARE Indexes CURSOR LOCAL FAST_FORWARD FOR SELECT TableName,IndexName,Columns FROM @Indexes;
OPEN Indexes;
FETCH NEXT FROM Indexes INTO @Table,@Name,@Columns;
WHILE @@FETCH_STATUS=0
BEGIN
	IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'Billing.'+@Table) AND name=@Name)
	BEGIN
		SET @Sql=N'CREATE UNIQUE INDEX '+QUOTENAME(@Name)+N' ON Billing.'+QUOTENAME(@Table)+N'('+@Columns+N');';
		EXEC(@Sql);
	END;
	FETCH NEXT FROM Indexes INTO @Table,@Name,@Columns;
END;
CLOSE Indexes;
DEALLOCATE Indexes;

DECLARE @Relationships TABLE(TableName sysname,ConstraintName sysname,Columns nvarchar(500),ParentTable sysname,ParentColumns nvarchar(500));
INSERT @Relationships VALUES
(N'AgencyBillReceivable',N'FK_AgencyBillReceivable_Tenant_FinanceCompany',N'TenantId,FinanceCompanyId',N'FinanceCompany',N'TenantId,FinanceCompanyId'),
(N'AgencyBillLateNotice',N'FK_LateNotice_Tenant_Receivable',N'TenantId,AgencyBillReceivableId',N'AgencyBillReceivable',N'TenantId,AgencyBillReceivableId'),
(N'AgencyBillLateNotice',N'FK_LateNotice_Tenant_Installment',N'TenantId,AgencyBillReceivableId,AgencyBillInstallmentId',N'AgencyBillInstallment',N'TenantId,AgencyBillReceivableId,AgencyBillInstallmentId'),
(N'NonPaymentCancellationReferral',N'FK_NonPaymentReferral_Tenant_Receivable',N'TenantId,AgencyBillReceivableId',N'AgencyBillReceivable',N'TenantId,AgencyBillReceivableId'),
(N'FinanceAgreement',N'FK_FinanceAgreement_Tenant_Receivable',N'TenantId,AgencyBillReceivableId',N'AgencyBillReceivable',N'TenantId,AgencyBillReceivableId'),
(N'FinanceAgreement',N'FK_FinanceAgreement_Tenant_Company',N'TenantId,FinanceCompanyId',N'FinanceCompany',N'TenantId,FinanceCompanyId'),
(N'AgencyBillReconciliationLine',N'FK_ReconciliationLine_Tenant_Header',N'TenantId,AgencyBillReconciliationId',N'AgencyBillReconciliation',N'TenantId,AgencyBillReconciliationId'),
(N'AgencyBillReconciliationLine',N'FK_ReconciliationLine_Tenant_Receivable',N'TenantId,AgencyBillReceivableId',N'AgencyBillReceivable',N'TenantId,AgencyBillReceivableId'),
(N'AgencyBillReconciliationLine',N'FK_ReconciliationLine_Tenant_Allocation',N'TenantId,AgencyBillReceivableId,PaymentAllocationId',N'AgencyBillPaymentAllocation',N'TenantId,AgencyBillReceivableId,AgencyBillPaymentAllocationId'),
(N'PremiumTrustTransaction',N'FK_PremiumTrust_Tenant_Receivable',N'TenantId,AgencyBillReceivableId',N'AgencyBillReceivable',N'TenantId,AgencyBillReceivableId'),
(N'PremiumTrustTransaction',N'FK_PremiumTrust_Tenant_Payment',N'TenantId,PaymentId',N'Payment',N'TenantId,PaymentId'),
(N'PremiumTrustTransaction',N'FK_PremiumTrust_Tenant_Allocation',N'TenantId,PaymentAllocationId',N'AgencyBillPaymentAllocation',N'TenantId,AgencyBillPaymentAllocationId');
DECLARE @Parent sysname,@ParentColumns nvarchar(500);
DECLARE Relationships CURSOR LOCAL FAST_FORWARD FOR SELECT TableName,ConstraintName,Columns,ParentTable,ParentColumns FROM @Relationships;
OPEN Relationships;
FETCH NEXT FROM Relationships INTO @Table,@Name,@Columns,@Parent,@ParentColumns;
WHILE @@FETCH_STATUS=0
BEGIN
	IF NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID(N'Billing.'+@Table) AND name=@Name)
	BEGIN
		SET @Sql=N'ALTER TABLE Billing.'+QUOTENAME(@Table)+N' WITH CHECK ADD CONSTRAINT '+QUOTENAME(@Name)+N' FOREIGN KEY('+@Columns+N') REFERENCES Billing.'+QUOTENAME(@Parent)+N'('+@ParentColumns+N');';
		EXEC(@Sql);
	END;
	FETCH NEXT FROM Relationships INTO @Table,@Name,@Columns,@Parent,@ParentColumns;
END;
CLOSE Relationships;
DEALLOCATE Relationships;

INSERT Billing.AgencyBillOption(AgencyBillOptionId,TenantId,OptionGroupCode,OptionCode,DisplayName,Description,NumericValue,IsDefault,IsActive,SortOrder,CreatedDateUtc,IsDeleted)
SELECT NEWID(),t.TenantId,v.GroupCode,v.Code,v.DisplayName,v.Description,v.NumericValue,v.IsDefault,1,v.SortOrder,SYSUTCDATETIME(),0
FROM Core.Tenant t CROSS JOIN (VALUES
(N'PaymentTerms',N'GraceDays',N'Installment grace days',N'Grace period for the initial synchronized installment.',CONVERT(decimal(18,4),10),CONVERT(bit,1),10),
(N'Reconciliation',N'VarianceTolerance',N'Statement variance tolerance',N'Maximum permitted absolute statement and line variance.',CONVERT(decimal(18,4),0),CONVERT(bit,1),10),
(N'ReferralDecision',N'Approved',N'Approve for cancellation review',N'Approval is not carrier confirmation or policy cancellation.',NULL,CONVERT(bit,0),10),
(N'ReferralDecision',N'Rejected',N'Reject referral',N'Record the reason for rejecting the referral.',NULL,CONVERT(bit,0),20),
(N'ReferralDecision',N'Withdrawn',N'Withdraw referral',N'Record the reason for withdrawing the referral.',NULL,CONVERT(bit,0),30),
(N'FinanceFundingStatus',N'Pending',N'Pending funding',N'Funding has not been confirmed.',NULL,CONVERT(bit,1),10),
(N'FinanceFundingStatus',N'Funded',N'Funded',N'Record funding evidence and date; does not create a payment.',NULL,CONVERT(bit,0),20),
(N'FinanceFundingStatus',N'Cancelled',N'Cancelled funding',N'Funding was cancelled; existing cash history is preserved.',NULL,CONVERT(bit,0),30)
)v(GroupCode,Code,DisplayName,Description,NumericValue,IsDefault,SortOrder)
WHERE NOT EXISTS(SELECT 1 FROM Billing.AgencyBillOption o WHERE o.TenantId=t.TenantId AND o.OptionGroupCode=v.GroupCode AND o.OptionCode=v.Code AND o.IsDeleted=0);
