using Ams.Infrastructure.Persistence.Repositories;
using Xunit;

namespace Ams.Application.Tests;

public sealed class BillingSettlementResourceTests
{
    [Theory]
    [InlineData("0193_BillingSettlementIntegrity.sql")]
    [InlineData("0194_BillingSettlementPermissions.sql")]
    [InlineData("0195_BillingSettlementControls.sql")]
    public void RegisteredSettlementMigrationsAreEmbedded(string name)
    {
        using var stream = typeof(AgencyBillRepository).Assembly.GetManifestResourceStream($"Ams.Infrastructure.Migrations.{name}");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        Assert.False(string.IsNullOrWhiteSpace(reader.ReadToEnd()));
    }

    [Fact]
    public void BillingControlsAddCheckedTenantRelationshipsAndConfigurationOnly()
    {
        using var stream = typeof(AgencyBillRepository).Assembly.GetManifestResourceStream("Ams.Infrastructure.Migrations.0195_BillingSettlementControls.sql");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();
        Assert.Contains("WITH CHECK ADD CONSTRAINT", sql);
        Assert.Contains("FK_ReconciliationLine_Tenant_Allocation", sql);
        Assert.Contains("FK_FinanceAgreement_Tenant_Company", sql);
        Assert.Contains("FK_PremiumTrust_Tenant_Payment", sql);
        Assert.Contains("VarianceTolerance", sql);
        Assert.Contains("ReferralDecision", sql);
        Assert.DoesNotContain("INSERT Billing.Payment(", sql);
        Assert.DoesNotContain("INSERT Billing.AgencyBillReceivable(", sql);
        Assert.DoesNotContain("INSERT Billing.PremiumTrustTransaction(", sql);
    }
}
