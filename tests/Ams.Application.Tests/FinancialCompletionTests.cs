using Ams.Application.Features.Finance;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Persistence.Repositories;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Dapper;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class FinancialCompletionTests
{
    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task FailedRefundWithoutConfirmation_StillReservesCapacityAndRollsBack()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        using var probe = await factory.CreateOpenConnectionAsync();
        var tenant = await probe.QueryFirstAsync<Guid>("SELECT TenantId FROM Billing.Payment WHERE IsDeleted=0;");
        const string marker = "Rollback refund capacity";
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new PromotionTransaction(factory).ExecuteAsync(tenant, Guid.NewGuid(), async () =>
        {
            using var cn = await factory.CreateOpenConnectionAsync();
            var payment = await cn.QueryFirstAsync<Guid>("SELECT PaymentId FROM Billing.Payment WHERE TenantId=@tenant AND IsDeleted=0;", new { tenant });
            var credential = Guid.NewGuid();
            var original = Guid.NewGuid();
            var failed = Guid.NewGuid();
            await cn.ExecuteAsync("INSERT Billing.PaymentGatewayCredential(PaymentGatewayCredentialId,TenantId,IntegrationConfigItemId,ProviderCode,EnvironmentCode,DisplayName,IsActive,CreatedDateUtc,IsDeleted) VALUES(@credential,@tenant,NEWID(),N'Stripe',N'Sandbox',N'Rollback only',1,SYSUTCDATETIME(),0); INSERT Billing.PaymentProcessorOperation(PaymentProcessorOperationId,TenantId,PaymentId,PaymentGatewayCredentialId,ProviderCode,OperationType,StatusCode,Amount,CurrencyCode,ProviderOperationId,RetryCount,CreatedDateUtc,IsDeleted) VALUES(@original,@tenant,@payment,@credential,N'Stripe',N'Charge',N'Succeeded',100,N'EUR',N'pi_rollback_only',0,SYSUTCDATETIME(),0),(@failed,@tenant,@payment,@credential,N'Stripe',N'Refund',N'Failed',70,N'EUR',NULL,0,SYSUTCDATETIME(),0);", new { tenant, payment, credential, original, failed });
            var repository = new PaymentPlatformRepository(factory, new EphemeralDataProtectionProvider());
            var reserved = await repository.ReserveReversalAsync(tenant, payment, credential, 30, false, "{}");
            Assert.Equal("EUR", reserved.CurrencyCode);
            Assert.Equal(30m, reserved.Amount);
            Assert.Equal(original, Guid.Parse(await cn.QuerySingleAsync<string>("SELECT JSON_VALUE(RequestPayloadJson,'$.OriginalChargeOperationId') FROM Billing.PaymentProcessorOperation WHERE PaymentProcessorOperationId=@id;", new { id = reserved.PaymentProcessorOperationId })));
            var sqlError = await Assert.ThrowsAsync<SqlException>(() => repository.ReserveReversalAsync(tenant, payment, credential, 1, false, "{}"));
            Assert.Equal(52633, sqlError.Number);
            return await Task.FromException<bool>(new InvalidOperationException(marker));
        }, CancellationToken.None));
        Assert.Equal(marker, error.Message);
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task ManualReversalAndInvoiceTransitions_AreLinkedIdempotentAndRollback()
    {
        SqlMapper.AddTypeHandler(new Ams.Infrastructure.Persistence.TypeHandlers.DateOnlyTypeHandler());
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        using var probe = await factory.CreateOpenConnectionAsync();
        var tenant = await probe.QueryFirstAsync<Guid>("SELECT TenantId FROM Billing.Invoice WHERE IsDeleted=0;");
        const string marker = "Rollback financial completion";
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new PromotionTransaction(factory).ExecuteAsync(tenant, Guid.NewGuid(), async () =>
        {
            using var cn = await factory.CreateOpenConnectionAsync();
            await cn.ExecuteAsync("""
                IF @@TRANCOUNT=0 THROW 52800,'Expected the rollback transaction.',1;
                IF NOT EXISTS(SELECT 1 FROM Finance.AccountingPeriod WHERE TenantId=@tenant AND IsDeleted=0 AND StartDate<='20990102' AND EndDate>='20990101')
                    INSERT Finance.AccountingPeriod(AccountingPeriodId,TenantId,PeriodCode,PeriodName,StartDate,EndDate,StatusCode,IsDeleted,CreatedDateUtc)
                    VALUES(NEWID(),@tenant,N'TEST-REV',N'Rollback reversal','20990101','20990102',N'Open',0,SYSUTCDATETIME());
                """, new { tenant });
            var chart = await cn.QueryFirstAsync<Guid>("SELECT ChartOfAccountId FROM Finance.ChartOfAccount WHERE TenantId=@tenant AND IsDeleted=0 AND IsActive=1 AND IsPostable=1;", new { tenant });
            var original = Guid.NewGuid();
            await cn.ExecuteAsync("INSERT Finance.JournalEntry(JournalEntryId,TenantId,EntryNumber,EntryDate,Description,TotalDebit,TotalCredit,StatusCode,IsDeleted) VALUES(@original,@tenant,@number,'20990101',N'Rollback only',100,100,N'Posted',0); INSERT Finance.JournalEntryLine(JournalEntryLineId,JournalEntryId,[LineNo],ChartOfAccountId,DebitAmount,CreditAmount,TenantId) VALUES(NEWID(),@original,1,@chart,100,0,@tenant),(NEWID(),@original,2,@chart,0,100,@tenant);", new { original, tenant, chart, number = $"TEST-{original:N}" });
            var journals = new JournalEntryRepository(factory);
            var request = new ReverseJournalEntryRequest { TenantId = tenant, ReversalDate = new DateOnly(2099, 1, 2), Reason = "Rollback correction" };
            var reversal = await journals.ReverseAsync(original, request);
            Assert.Equal(reversal, await journals.ReverseAsync(original, request));
            Assert.Equal(2, await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Finance.JournalControl WHERE TenantId=@tenant AND JournalEntryId IN (@original,@reversal) AND ControlStatus=N'GL verified'", new { tenant, original, reversal }));
            Assert.Equal(original, await cn.QuerySingleAsync<Guid>("SELECT SourceEventId FROM Finance.JournalEntry WHERE JournalEntryId=@reversal;", new { reversal }));
            Assert.Equal("Posted", await cn.QuerySingleAsync<string>("SELECT StatusCode FROM Finance.JournalEntry WHERE JournalEntryId=@original;", new { original }));
            Assert.Equal(100m, await cn.QuerySingleAsync<decimal>("SELECT CreditAmount FROM Finance.JournalEntryLine WHERE JournalEntryId=@reversal AND [LineNo]=1;", new { reversal }));
            var invoice = Guid.NewGuid();
            await cn.ExecuteAsync("INSERT Billing.Invoice(InvoiceId,TenantId,CompanyId,AccountId,InvoiceNumber,InvoiceDate,DueDate,InvoiceStatusCodeId,CurrencyCode,SubtotalAmount,TaxAmount,TotalAmount,BalanceAmount,IsDeleted) SELECT TOP(1) @invoice,TenantId,CompanyId,AccountId,@number,'20990101','20990131',22,CurrencyCode,100,0,100,100,0 FROM Billing.Invoice WHERE TenantId=@tenant AND IsDeleted=0; INSERT Billing.InvoiceLine(InvoiceLineId,InvoiceId,[LineNo],LineDescription,Quantity,UnitPrice,LineAmount,TaxAmount,TenantId,IsDeleted) VALUES(NEWID(),@invoice,1,N'Rollback only',1,100,100,0,@tenant,0);", new { invoice, tenant, number = $"TEST-{invoice:N}" });
            var invoices = new InvoiceRepository(factory);
            await invoices.TransitionAsync(invoice, tenant, false, null);
            await invoices.TransitionAsync(invoice, tenant, false, null);
            Assert.Equal("Finalized", (await invoices.GetByIdAsync(invoice))!.StatusName);
            await invoices.TransitionAsync(invoice, tenant, true, null);
            await invoices.TransitionAsync(invoice, tenant, true, null);
            Assert.Equal(0m, (await invoices.GetByIdAsync(invoice))!.BalanceAmount);
            Assert.Equal("Void", (await invoices.GetByIdAsync(invoice))!.StatusName);
            return await Task.FromException<bool>(new InvalidOperationException(marker));
        }, CancellationToken.None));
        Assert.Equal(marker, error.Message);
    }
}
