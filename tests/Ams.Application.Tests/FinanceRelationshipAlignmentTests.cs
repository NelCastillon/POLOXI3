using System.Data;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.Finance;
using Ams.Application.Features.Billing;
using Ams.Infrastructure.Persistence.Repositories;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Ams.Application.Tests;

public sealed class FinanceRelationshipAlignmentTests
{
    [Theory]
    [InlineData(-1, -1)]
    [InlineData(10, 9)]
    [InlineData(1.001, 1.001)]
    public async Task CreateRejectsInvalidTotalsBeforeDatabaseAccess(double debit, double credit)
    {
        var repository = new JournalEntryRepository(new RejectConnectionFactory());
        var request = Draft();
        request.TotalDebit = (decimal)debit;
        request.TotalCredit = (decimal)credit;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => repository.CreateAsync(request));
        Assert.Contains("balanced, nonnegative", error.Message);
    }

    [Fact]
    public async Task CreateRejectsEmptyTenantBeforeDatabaseAccess()
    {
        var request = Draft();
        request.TenantId = Guid.Empty;
        await Assert.ThrowsAsync<InvalidOperationException>(() => new JournalEntryRepository(new RejectConnectionFactory()).CreateAsync(request));
    }

    [Theory]
    [InlineData("Posted")]
    [InlineData("Reversed")]
    public async Task CreateCannotBypassDraftAndLineValidation(string status)
    {
        var request = Draft();
        request.StatusCode = status;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new JournalEntryRepository(new RejectConnectionFactory()).CreateAsync(request));
        Assert.Contains("add balanced GL lines", error.Message);
    }

    [Fact]
    public async Task UpdateRejectsUnsupportedTransitionsBeforeDatabaseAccess()
    {
        var request = new UpdateJournalEntryRequest { TenantId = Guid.NewGuid(), JournalEntryId = Guid.NewGuid(), TotalDebit = 10, TotalCredit = 10, StatusCode = "Reversed" };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new JournalEntryRepository(new RejectConnectionFactory()).UpdateAsync(request.JournalEntryId, request));
        Assert.Contains("validated posting", error.Message);
    }

    [Fact]
    public void JournalPostingChecksClosedPeriodsAndTenantScope()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var source = File.ReadAllText(Path.Combine(root, "src", "Ams.Infrastructure", "Persistence", "Repositories", "JournalEntryRepository.cs"));
        Assert.Contains("THROW 52562", source);
        Assert.Contains("Finance.AccountingPeriod WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId", source);
        Assert.Contains("StatusCode IN(N'Closed',N'Locked')", source);
    }

    [Fact]
    public void PostingMigrationPreservesRetryAndTenantBoundaries()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var sql = File.ReadAllText(Path.Combine(root, "src", "Ams.Infrastructure", "Migrations", "0189_EndorsementFinanceRelationships.sql"));
        foreach (var field in new[] { "TenantId", "CreatedDateUtc", "CreatedByUserId", "ModifiedDateUtc", "ModifiedByUserId", "IsDeleted" })
            Assert.Contains(field, sql);
        Assert.Contains("UX_EndorsementPosting_Work", sql);
        Assert.Contains("UX_EndorsementPosting_Journal", sql);
        Assert.Contains("IF @@TRANCOUNT=0 THROW", sql);
        Assert.Contains("WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AccountingWorkId=@AccountingWorkId) RETURN", sql);
        Assert.Contains("SUM(CreditAmount-DebitAmount)", sql);
        Assert.Contains("i.PolicyTermId=s.PolicyTermId AND i.CurrencyCode=s.CurrencyCode", sql);
        Assert.DoesNotContain("INSERT Finance.JournalEntry", sql);
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task JournalRegisterEligibilityQueryMatchesLiveSchema()
    {
        var repository = new JournalEntryRepository(new LiveConnectionFactory());
        var page = await repository.SearchAsync(Guid.NewGuid(), null);
        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalCount);
        Assert.Null(await repository.GetByIdAsync(Guid.NewGuid()));
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task FinanceDetailQueriesMatchLiveSchema()
    {
        var factory = new LiveConnectionFactory();
        var invoiceLines = new InvoiceLineRepository(factory);
        Assert.Null(await invoiceLines.GetByIdAsync(Guid.NewGuid()));
        Assert.Empty((await invoiceLines.SearchAsync(Guid.NewGuid(), null)).Items);
        var journalLines = new JournalEntryLineRepository(factory);
        Assert.Null(await journalLines.GetByIdAsync(Guid.NewGuid()));
        Assert.Empty(await journalLines.GetByJournalEntryIdAsync(Guid.NewGuid()));
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task AgencyBillAllocationSqlCompilesAndRejectsMissingPayment()
    {
        var repository = new AgencyBillRepository(new LiveConnectionFactory());
        var error = await Assert.ThrowsAsync<SqlException>(() => repository.AllocatePaymentAsync(
            new AllocateAgencyBillPaymentRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, 1m, null, null)));
        Assert.Equal(51000,error.Number);
    }

    private static CreateJournalEntryRequest Draft() => new() { TenantId = Guid.NewGuid(), EntryNumber = "TEST", Description = "Validation only", TotalDebit = 10, TotalCredit = 10, StatusCode = "Draft" };

    private sealed class RejectConnectionFactory : ISqlConnectionFactory
    {
        public Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default)
            => throw new Xunit.Sdk.XunitException("Invalid requests must be rejected before database access.");
    }

    private sealed class LiveConnectionFactory : ISqlConnectionFactory
    {
        public async Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default)
        {
            var connection = new SqlConnection(SqlIntegrationConnection.GetRequired());
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
    }
}
