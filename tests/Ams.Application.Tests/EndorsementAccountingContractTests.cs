using System.ComponentModel.DataAnnotations;
using Ams.Application.Features.Billing;
using Xunit;

namespace Ams.Application.Tests;

public sealed class EndorsementAccountingContractTests
{
    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.001")]
    public void AllocationRejectsInvalidAmounts(string amount)
    {
        var request = new AllocateEndorsementCreditRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), null);
        var results = Validate(request);
        Assert.Contains(results, x => x.MemberNames.Contains(nameof(request.Amount)));
    }

    [Fact]
    public void AllocationRejectsEmptyIdentifiers()
    {
        var results = Validate(new AllocateEndorsementCreditRequest(Guid.Empty, Guid.Empty, Guid.Empty, 1, null));
        Assert.Contains(results, x => x.MemberNames.Contains("TenantId"));
        Assert.Contains(results, x => x.MemberNames.Contains("AllocationId"));
        Assert.Contains(results, x => x.MemberNames.Contains("AgencyBillInstallmentId"));
    }

    [Fact]
    public void AllocationAcceptsValidPartialCredit()
        => Assert.Empty(Validate(new AllocateEndorsementCreditRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 20.01m, "Partial allocation")));

    [Fact]
    public void SettingsRejectEmptyTenant()
        => Assert.Contains(Validate(new UpdateEndorsementAccountingOptionRequest(Guid.Empty, "2300", null, true)), x => x.MemberNames.Contains("TenantId"));

    [Fact]
    public void PostingUsesAuthoritativeSchemaAndExplicitAllocation()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var sql = File.ReadAllText(Path.Combine(root, "src", "Ams.Infrastructure", "Migrations", "0167_EndorsementAccountingIntegration.sql"));
        var worker = File.ReadAllText(Path.Combine(root, "Ams.Worker", "Endorsements", "PolicyEndorsementAccountingWorkerService.cs"));
        Assert.Contains("ChartOfAccountId", sql);
        Assert.Contains("ReversalJournalEntryId", sql);
        Assert.Contains("r.AccountId=@Account AND r.CurrencyCode=@Currency", sql);
        Assert.Contains("BalanceAmount>=@Amount", sql);
        Assert.Contains("Master.StatusCategory", sql);
        Assert.Contains("EXEC Accounting.PostEndorsement", worker);
        Assert.Contains("LineDescription,Quantity,UnitPrice,LineAmount,TaxAmount", worker);
        Assert.Contains("InvoiceStatusCodeId=@InvoiceStatusId", sql);
        Assert.DoesNotContain("InvoiceStatusCodeId=CASE", sql);
    }

    [Fact]
    public void PolicyCreatedSynchronizationUsesActualSchemaAndPreservesCompletedBalances()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var source = File.ReadAllText(Path.Combine(root, "src", "Ams.Infrastructure", "Persistence", "Repositories", "PolicyAccountingRepository.cs"));
        var sql = source[source.IndexOf("public async Task ProcessPolicyCreatedEventAsync", StringComparison.Ordinal)..];
        Assert.Contains("Finance.ChartOfAccount", sql);
        Assert.Contains("JournalEntryLineId,JournalEntryId,ChartOfAccountId", sql);
        Assert.Contains("LineDescription,Quantity,UnitPrice,LineAmount,TaxAmount", sql);
        Assert.Contains("@InvoiceStatusId", sql);
        Assert.Contains("StatusCode=N'Synchronized' AND IsDeleted=0) BEGIN COMMIT; RETURN; END", sql);
        Assert.Contains("@CommissionAmount>@Premium THROW", sql);
        Assert.DoesNotContain("INSERT Finance.JournalEntryLine VALUES", sql);
        Assert.DoesNotContain("JOIN Finance.GLAccount", sql);
    }

    [Fact]
    public void ExistingPolicyBackfillHoldsUnknownAccountingAndPreservesExistingRecords()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var sql = File.ReadAllText(Path.Combine(root, "src", "Ams.Infrastructure", "Migrations", "0168_ExistingPolicyAccountingBackfill.sql"));
        var worker = File.ReadAllText(Path.Combine(root, "Ams.Worker", "Accounting", "PolicyCreatedAccountingWorkerService.cs"));
        Assert.Contains("p.AnnualPremium,p.AnnualPremium,NULL,NULL,NULL,NULL,NULL,N'Partial'", sql);
        Assert.Contains("N'ConfigurationRequired',0", sql);
        Assert.Contains("pt.TenantId=p.TenantId AND pt.PolicyId=p.PolicyId", sql);
        Assert.Contains("e.PolicyTermId=pt.PolicyTermId", sql);
        Assert.Contains("StatusCode IN(N'Pending',N'Failed')", worker);
        Assert.Contains("@ExistingAccountingReviewed", sql);
        Assert.Contains("DataCompletenessCode=N'Verified'", sql);
        Assert.Contains("automatic backfill posting would risk duplicates", sql);
        Assert.DoesNotContain("INSERT Finance.JournalEntry", sql);
    }

    [Fact]
    public void SourceRepairsUseExactLinksAndRejectConflictingPremiumEvidence()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var sql = File.ReadAllText(Path.Combine(root, "src", "Ams.Infrastructure", "Migrations", "0169_PolicyAccountingSourceRepairs.sql"));
        Assert.Contains("SELECT c.CarrierId,c.TenantId,c.CarrierName,c.IsActive,c.CreatedDateUtc", sql);
        Assert.Contains("p.TenantId=c.TenantId AND p.CarrierId=c.CarrierId", sql);
        Assert.Contains("b.PolicyBindTransactionId=p.PolicyBindTransactionId AND b.PolicyId=p.PolicyId", sql);
        Assert.Contains("HAVING COUNT(DISTINCT Premium)=1", sql);
        Assert.Contains("e.StatusCode=N'ConfigurationRequired'", sql);
        Assert.Contains("INSERT Policy.PolicyAuditEvent", sql);
        Assert.DoesNotContain("StatusCode=N'Pending'", sql);
        Assert.DoesNotContain("INSERT Finance.JournalEntry", sql);
    }

    private static List<ValidationResult> Validate(object value)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(value, new ValidationContext(value), results, true);
        return results;
    }
}
