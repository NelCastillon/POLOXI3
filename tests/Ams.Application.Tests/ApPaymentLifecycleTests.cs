using System.Data;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.Finance;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class ApPaymentLifecycleTests
{
    [Theory]
    [InlineData(0, "Pending")]
    [InlineData(1.001, "Pending")]
    [InlineData(1, "Unknown")]
    [InlineData(1, "Void")]
    public async Task CreateRejectsInvalidPaymentBeforeSql(double amount, string status)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ApPaymentRepository(new RejectFactory()).CreateAsync(
            new CreateApPaymentRequest { TenantId = Guid.NewGuid(), VendorId = Guid.NewGuid(), Amount = (decimal)amount, StatusCode = status }));
    }

    [Theory]
    [InlineData(10, "Open")]
    [InlineData(0, "Paid")]
    public async Task InvoiceCreationCannotFabricatePayments(double paid, string status)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ApInvoiceRepository(new RejectFactory()).CreateAsync(
            new CreateApInvoiceRequest { TenantId = Guid.NewGuid(), VendorId = Guid.NewGuid(), InvoiceNumber = "VALIDATION", Amount = 100,
                AmountPaid = (decimal)paid, StatusCode = status, InvoiceDate = new DateOnly(2026, 1, 1), DueDate = new DateOnly(2026, 1, 2) }));
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task ProcessResaveAndVoid_ApplyExactlyOneDeltaAndRollback()
    {
        SqlMapper.AddTypeHandler(new Ams.Infrastructure.Persistence.TypeHandlers.DateOnlyTypeHandler());
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        using var probe = await factory.CreateOpenConnectionAsync();
        var source = await probe.QueryFirstAsync<Source>("SELECT TOP(1) i.TenantId,i.VendorId,i.ApInvoiceId FROM Finance.ApInvoice i JOIN Finance.Vendor v ON v.VendorId=i.VendorId AND v.TenantId=i.TenantId AND v.IsDeleted=0 WHERE i.IsDeleted=0 ORDER BY i.ApInvoiceId;");
        const string marker = "Rollback AP lifecycle regression";
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new PromotionTransaction(factory).ExecuteAsync(source.TenantId, Guid.NewGuid(), async () =>
        {
            using var cn = await factory.CreateOpenConnectionAsync();
            await cn.ExecuteAsync("UPDATE Finance.ApInvoice SET Amount=100,AmountPaid=20,StatusCode=N'Open' WHERE ApInvoiceId=@ApInvoiceId AND TenantId=@TenantId;", source);
            var repository = new ApPaymentRepository(factory);
            var request = new CreateApPaymentRequest { TenantId = source.TenantId, VendorId = source.VendorId, ApInvoiceId = source.ApInvoiceId, Amount = 10, StatusCode = "Pending", PaymentDate = new DateOnly(2026, 1, 2), ReferenceNumber = "Rollback-only AP regression" };
            var id = await repository.CreateAsync(request);
            var update = new UpdateApPaymentRequest { ApPaymentId = id, TenantId = request.TenantId, VendorId = request.VendorId, ApInvoiceId = request.ApInvoiceId, Amount = request.Amount, PaymentDate = request.PaymentDate, PaymentMethodCode = request.PaymentMethodCode, ReferenceNumber = request.ReferenceNumber, StatusCode = "Processed" };
            await repository.UpdateAsync(id, update);
            Assert.Equal(30m, await Paid(cn, source));
            var invoiceRepository = new ApInvoiceRepository(factory);
            var invoice = (await invoiceRepository.GetByIdAsync(source.ApInvoiceId))!;
            await invoiceRepository.UpdateAsync(invoice.ApInvoiceId, new UpdateApInvoiceRequest
            {
                ApInvoiceId = invoice.ApInvoiceId, TenantId = invoice.TenantId, VendorId = invoice.VendorId,
                InvoiceNumber = invoice.InvoiceNumber, InvoiceDate = invoice.InvoiceDate, DueDate = invoice.DueDate,
                Amount = invoice.Amount, AmountPaid = 0, TaxAmount = invoice.TaxAmount, StatusCode = "Open",
                GLAccountId = invoice.GLAccountId, AgreementId = invoice.AgreementId, Notes = "Stale balance resave"
            });
            Assert.Equal(30m, await Paid(cn, source));
            update.Notes = "Metadata-only resave";
            await repository.UpdateAsync(id, update);
            Assert.Equal(30m, await Paid(cn, source));
            update.StatusCode = "Void";
            await repository.UpdateAsync(id, update);
            Assert.Equal(20m, await Paid(cn, source));
            await repository.UpdateAsync(id, update);
            Assert.Equal(20m, await Paid(cn, source));
            return await Task.FromException<bool>(new InvalidOperationException(marker));
        }, CancellationToken.None));
        Assert.Equal(marker, error.Message);
    }

    private static Task<decimal> Paid(IDbConnection cn, Source source) => cn.QuerySingleAsync<decimal>("SELECT AmountPaid FROM Finance.ApInvoice WHERE ApInvoiceId=@ApInvoiceId AND TenantId=@TenantId;", source);
    private sealed class Source { public Guid TenantId { get; set; } public Guid VendorId { get; set; } public Guid ApInvoiceId { get; set; } }
    private sealed class RejectFactory : ISqlConnectionFactory
    {
        public Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default) => throw new Xunit.Sdk.XunitException("Invalid payment accessed SQL.");
    }
}
