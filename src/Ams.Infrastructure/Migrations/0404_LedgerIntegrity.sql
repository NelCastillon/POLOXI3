-- Financial integrity guards
CREATE OR ALTER TRIGGER Finance.TR_LedgerProjection_GL ON Finance.GeneralLedgerEntry AFTER INSERT, UPDATE, DELETE AS
BEGIN
	SET NOCOUNT ON;
	IF EXISTS (SELECT 1 FROM deleted) THROW 52741,'Ledger rows are immutable. Post a reversal instead.',1;
	IF EXISTS (SELECT 1 FROM inserted g WHERE NOT EXISTS (
		SELECT 1 FROM Finance.JournalEntryLine l
		JOIN Finance.JournalEntry j ON j.JournalEntryId=l.JournalEntryId AND j.TenantId=l.TenantId
		JOIN Finance.ChartOfAccount a ON a.TenantId=l.TenantId AND a.ChartOfAccountId=l.ChartOfAccountId
		JOIN Finance.AccountingPeriod p WITH(HOLDLOCK) ON p.TenantId=j.TenantId AND p.AccountingPeriodId=g.AccountingPeriodId
		WHERE l.JournalEntryLineId=g.JournalEntryLineId AND l.TenantId=g.TenantId AND l.ChartOfAccountId=g.ChartOfAccountId
		  AND l.DebitAmount=g.DebitAmount AND l.CreditAmount=g.CreditAmount AND j.EntryDate=g.EntryDate
		  AND (a.CompanyId=g.CompanyId OR (a.CompanyId IS NULL AND g.CompanyId IS NULL))
		  AND j.IsDeleted=0 AND j.StatusCode=N'Posted' AND p.IsDeleted=0 AND p.StatusCode=N'Open'
		  AND g.EntryDate BETWEEN p.StartDate AND p.EndDate
	)) THROW 52742,'Ledger rows must match a posted journal line and its open period.',1;
END;
GO
CREATE OR ALTER TRIGGER Finance.TR_PeriodOwner_GL ON Finance.AccountingPeriod AFTER UPDATE AS
BEGIN
	SET NOCOUNT ON;
	IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.AccountingPeriodId=i.AccountingPeriodId WHERE i.TenantId<>d.TenantId)
		THROW 52743,'An accounting period cannot change tenants.',1;
END;
GO
CREATE OR ALTER TRIGGER Finance.TR_BankReconciliation_GL ON Finance.BankReconciliation AFTER INSERT, UPDATE AS
BEGIN
	SET NOCOUNT ON;
	IF EXISTS (SELECT 1 FROM inserted WHERE IsDeleted=0 AND StatusCode=N'Reconciled'
		AND (Discrepancy<>0 OR BankBalance+OutstandingDeposits-OutstandingChecks<>BookBalance))
		THROW 52744,'Resolve the adjusted bank discrepancy before reconciling.',1;
END;
