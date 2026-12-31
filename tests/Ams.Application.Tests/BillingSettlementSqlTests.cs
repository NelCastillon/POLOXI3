using Ams.Application.Features.Billing;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class BillingSettlementSqlTests
{
    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task AllocationRetryReversalScheduleAndReconciliationRemainBalanced()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        var transactions = new PromotionTransaction(factory);
        var repository = new AgencyBillRepository(factory);
        var invoiceId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var receivableId = Guid.NewGuid();
        var directInvoiceId = Guid.NewGuid();
        Guid tenantId;
        using (var cn = await factory.CreateOpenConnectionAsync())
            tenantId = await cn.ExecuteScalarAsync<Guid>("SELECT TOP(1) p.TenantId FROM Billing.Payment p WHERE p.IsDeleted=0 AND p.StatusCode=N'Applied' AND (SELECT COUNT(DISTINCT o.OptionCode) FROM Accounting.PolicyAccountingOption o JOIN Finance.ChartOfAccount a ON a.TenantId=o.TenantId AND a.AccountCode=o.TextValue AND a.IsDeleted=0 AND a.IsActive=1 AND a.IsPostable=1 WHERE o.TenantId=p.TenantId AND o.OptionGroupCode=N'GLAccount' AND o.OptionCode IN(N'PremiumTrustCash',N'AccountsReceivable') AND o.IsActive=1 AND o.IsDeleted=0)=2 AND NOT EXISTS(SELECT 1 FROM Finance.AccountingPeriod ap WHERE ap.TenantId=p.TenantId AND ap.IsDeleted=0 AND CONVERT(date,SYSUTCDATETIME()) BETWEEN ap.StartDate AND ap.EndDate AND ap.StatusCode IN(N'Closed',N'Locked')) ORDER BY p.PaymentId;");
        Assert.NotEqual(Guid.Empty, tenantId);

        await Assert.ThrowsAsync<RollbackOnlyException>(() => transactions.ExecuteAsync(tenantId, invoiceId, async () =>
        {
            using var cn = await factory.CreateOpenConnectionAsync();
            using var migration = typeof(AgencyBillRepository).Assembly.GetManifestResourceStream("Ams.Infrastructure.Migrations.0195_BillingSettlementControls.sql");
            Assert.NotNull(migration);
            using var reader = new StreamReader(migration);
            var migrationSql = await reader.ReadToEndAsync();
            await cn.ExecuteAsync(migrationSql);
            await cn.ExecuteAsync(migrationSql);
            const string seed = """
IF @@TRANCOUNT=0 THROW 52800,'Expected the rollback transaction.',1;
DECLARE @PostingDate date=CONVERT(date,SYSUTCDATETIME());
IF NOT EXISTS(SELECT 1 FROM Finance.AccountingPeriod WHERE TenantId=@TenantId AND IsDeleted=0 AND @PostingDate BETWEEN StartDate AND EndDate)
    INSERT Finance.AccountingPeriod(AccountingPeriodId,TenantId,PeriodCode,PeriodName,StartDate,EndDate,StatusCode,IsDeleted,CreatedDateUtc)
    VALUES(NEWID(),@TenantId,N'TEST-AR',N'Rollback settlement',@PostingDate,@PostingDate,N'Open',0,SYSUTCDATETIME());
DECLARE @Account UNIQUEIDENTIFIER,@Currency NVARCHAR(3),@Method NVARCHAR(30),@PaymentStatus INT,@InvoiceStatus INT;
SELECT TOP(1) @Account=AccountId,@Currency=CurrencyCode,@Method=PaymentMethodCode,@PaymentStatus=PaymentStatusCodeId FROM Billing.Payment WHERE TenantId=@TenantId AND IsDeleted=0 AND StatusCode=N'Applied' ORDER BY PaymentId;
SELECT @InvoiceStatus=s.StatusCodeId FROM Master.StatusCode s JOIN Master.StatusCategory c ON c.StatusCategoryId=s.StatusCategoryId WHERE c.CategoryCode=N'INVOICE' AND s.StatusCode=N'FINALIZED' AND s.IsActive=1;
INSERT Billing.Invoice(InvoiceId,TenantId,AccountId,InvoiceNumber,InvoiceDate,DueDate,InvoiceStatusCodeId,CurrencyCode,TotalAmount,BalanceAmount,BillingTypeCode,StatusCode)
VALUES(@InvoiceId,@TenantId,@Account,CONCAT(N'TEST-',REPLACE(CONVERT(NVARCHAR(36),@InvoiceId),N'-',N'')),CONVERT(date,SYSUTCDATETIME()),CONVERT(date,SYSUTCDATETIME()),@InvoiceStatus,@Currency,100,100,N'AgencyBill',N'Open'),
(@DirectInvoiceId,@TenantId,@Account,CONCAT(N'TEST-',REPLACE(CONVERT(NVARCHAR(36),@DirectInvoiceId),N'-',N'')),CONVERT(date,SYSUTCDATETIME()),CONVERT(date,SYSUTCDATETIME()),@InvoiceStatus,@Currency,100,100,N'DirectBill',N'Open');
INSERT Billing.Payment(PaymentId,TenantId,AccountId,PaymentNumber,PaymentDate,PaymentMethodCode,CurrencyCode,TotalAmount,Amount,PaymentStatusCodeId,StatusCode)
VALUES(@PaymentId,@TenantId,@Account,CONCAT(N'TEST-',REPLACE(CONVERT(NVARCHAR(36),@PaymentId),N'-',N'')),CONVERT(date,SYSUTCDATETIME()),@Method,@Currency,100,100,@PaymentStatus,N'Applied');
INSERT Billing.AgencyBillReceivable(AgencyBillReceivableId,TenantId,ReceivableNumber,SourceTypeCode,SourceInvoiceId,AccountId,BillingTypeCode,CurrencyCode,TransactionDate,DueDate,OriginalAmount,AllocatedAmount,AdjustedAmount,StatusCode,DelinquencyStageCode)
VALUES(@ReceivableId,@TenantId,CONCAT(N'TEST-',REPLACE(CONVERT(NVARCHAR(36),@ReceivableId),N'-',N'')),N'BillingInvoice',@InvoiceId,@Account,N'AgencyBill',@Currency,CONVERT(date,SYSUTCDATETIME()),CONVERT(date,SYSUTCDATETIME()),100,0,0,N'Open',N'Current');
""";
            await cn.ExecuteAsync(seed, new { TenantId = tenantId, InvoiceId = invoiceId, PaymentId = paymentId, ReceivableId = receivableId, DirectInvoiceId = directInvoiceId });
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var installments = await repository.CreateInstallmentScheduleAsync(new(tenantId, receivableId, 3, today, 1, 0, null));
            Assert.Equal(100m, installments.Sum(x => x.InstallmentAmount));
            Assert.Equal(3, installments.Count);
            var request = new AllocateAgencyBillPaymentRequest(tenantId, paymentId, receivableId, installments[0].AgencyBillInstallmentId, 30m, "Rollback-only settlement test", null, Guid.NewGuid());
            var allocationId = await repository.AllocatePaymentAsync(request);
            Assert.Equal(allocationId, await repository.AllocatePaymentAsync(request));
            Assert.Equal(70m, await cn.ExecuteScalarAsync<decimal>("SELECT BalanceAmount FROM Billing.Invoice WHERE InvoiceId=@invoiceId", new { invoiceId }));
            Assert.Equal(1, await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Finance.JournalEntry WHERE TenantId=@tenantId AND SourceEventId=@allocationId", new { tenantId, allocationId }));
            var reversal = new ReverseAgencyBillPaymentAllocationRequest(tenantId, allocationId, "Rollback-only reversal", null);
            var reversalId = await repository.ReverseAllocationAsync(reversal);
            Assert.Equal(reversalId, await repository.ReverseAllocationAsync(reversal));
            Assert.Equal(2, await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Finance.JournalControl WHERE TenantId=@tenantId AND SourceEventId IN (@allocationId,@reversalId) AND ControlStatus=N'GL verified'", new { tenantId, allocationId, reversalId }));
            Assert.Equal(100m, await cn.ExecuteScalarAsync<decimal>("SELECT BalanceAmount FROM Billing.Invoice WHERE InvoiceId=@invoiceId", new { invoiceId }));
            Assert.Equal(0, await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Finance.JournalEntry j WHERE j.SourceEventId IN(@allocationId,@reversalId) AND (j.TotalDebit<>j.TotalCredit OR j.TotalDebit<>(SELECT SUM(DebitAmount) FROM Finance.JournalEntryLine l WHERE l.JournalEntryId=j.JournalEntryId) OR j.TotalCredit<>(SELECT SUM(CreditAmount) FROM Finance.JournalEntryLine l WHERE l.JournalEntryId=j.JournalEntryId))", new { allocationId, reversalId }));

            var sync = await repository.SynchronizeAsync(new(tenantId, today, today, null));
            Assert.Equal(0, sync.AllocationsCreated);
            Assert.Equal(0, sync.TrustTransactionsCreated);
            Assert.Equal(0, await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Billing.AgencyBillReceivable WHERE SourceInvoiceId=@directInvoiceId", new { directInvoiceId }));
            Assert.Equal(100m, await cn.ExecuteScalarAsync<decimal>("SELECT BalanceAmount FROM Billing.AgencyBillReceivable WHERE AgencyBillReceivableId=@receivableId", new { receivableId }));

            var statementRequest = new CreateAgencyBillReconciliationRequest(tenantId, $"TEST-{invoiceId:N}", today, today, today, 100m, null);
            var reconciliationId = await repository.CreateReconciliationAsync(statementRequest);
            Assert.Equal(reconciliationId, await repository.CreateReconciliationAsync(statementRequest));
            var lineId = await repository.AddReconciliationLineAsync(new(tenantId, reconciliationId, receivableId, null, "Test source", 90m, 999m, "Unverified statement input", null));
            await repository.UpdateReconciliationLineAsync(new(tenantId, lineId, 100m, "Verified against original statement", null));
            Assert.Equal("Matched", await cn.ExecuteScalarAsync<string>("SELECT MatchStatusCode FROM Billing.AgencyBillReconciliationLine WHERE TenantId=@tenantId AND AgencyBillReconciliationLineId=@lineId", new { tenantId, lineId }));
            Assert.Equal(1, await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Billing.AgencyBillAuditEvent WHERE TenantId=@tenantId AND EntityId=@lineId AND EventTypeCode=N'Corrected' AND OldValueJson IS NOT NULL AND NewValueJson IS NOT NULL", new { tenantId, lineId }));
            await repository.CompleteReconciliationAsync(new(tenantId, reconciliationId, 0m, null));
            await repository.CompleteReconciliationAsync(new(tenantId, reconciliationId, 0m, null));
            var workspace = await repository.GetWorkspaceAsync(tenantId);
            Assert.Equal(100m, workspace.ReconciliationLines.Single(x => x.AgencyBillReconciliationId == reconciliationId).SubledgerAmount);
            Assert.Equal("Completed", workspace.Reconciliations.Single(x => x.AgencyBillReconciliationId == reconciliationId).StatusCode);
            Assert.Contains(workspace.AvailablePayments, x => x.PaymentId == paymentId && x.AvailableAmount == 100m);

            var staleStatement = await repository.CreateReconciliationAsync(statementRequest with { StatementReference = $"STALE-{invoiceId:N}" });
            await repository.AddReconciliationLineAsync(new(tenantId, staleStatement, receivableId, null, "Invoice", 100m, 100m, null, null));
            await repository.AllocatePaymentAsync(request with { AllocationAmount = 20m, IdempotencyKey = Guid.NewGuid() });
            var staleError = await Assert.ThrowsAsync<SqlException>(() => repository.CompleteReconciliationAsync(new(tenantId, staleStatement, 999999m, null)));
            Assert.Equal(51000, staleError.Number);
            Assert.Contains("Subledger sources changed", staleError.Message);
            return await Task.FromException<bool>(new RollbackOnlyException());
        }, CancellationToken.None));

        using var verification = await factory.CreateOpenConnectionAsync();
        Assert.Equal(0, await verification.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Billing.Invoice WHERE InvoiceId IN(@invoiceId,@directInvoiceId)", new { invoiceId, directInvoiceId }));
        Assert.Equal(0, await verification.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Billing.Payment WHERE PaymentId=@paymentId", new { paymentId }));
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task EmptyWorkspaceQueriesMatchLiveSchema()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        var workspace = await new AgencyBillRepository(factory).GetWorkspaceAsync(Guid.NewGuid());
        Assert.Empty(workspace.Receivables);
        Assert.Empty(workspace.AvailablePayments);
        Assert.Empty(workspace.ReconciliationLines);
    }

    private sealed class RollbackOnlyException : Exception;
}
