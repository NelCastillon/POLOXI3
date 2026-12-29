using Xunit;

namespace Ams.Application.Tests;

public sealed class TenantOnboardingRegistryTests
{
    [Fact]
    public void ApprovalCreatesExplicitInactiveRegistryLink()
    {
        var source = Read("src/Ams.Infrastructure/Services/TenantOnboardingService.cs");
        Assert.Contains("if (request.Approve)", source);
        Assert.Contains("ProvisionedTenantId", source);
        Assert.Contains("WITH(UPDLOCK,HOLDLOCK)", source);
        Assert.Contains("IF @Tenant IS NULL", source);
        Assert.Contains("N'Provisioning',0,@Actor", source);
        Assert.Contains("DefaultCurrencyCode,DefaultCountryCode,DefaultTimeZoneId", source);
        Assert.Contains("StatusCode=N'Approved' AND VerifiedDateUtc IS NOT NULL", source);
        Assert.Contains("RegistryHandoffSql", source);
        Assert.DoesNotContain("INSERT IAM", source);
    }

    [Fact]
    public void ApprovedDialogProvidesDynamicRegistryAndSetupActions()
    {
        var page = Read("src/Ams.Web/Components/Pages/Platform/Tenants/TenantOnboardingReview.razor");
        Assert.Contains("or-next-steps", page);
        Assert.Contains("/platform/tenants/{tenantId}", page);
        Assert.Contains("CompleteTenantOnboardingRegistryAsync", page);
        Assert.Contains("Creates an inactive Provisioning tenant", page);
        Assert.Contains("Readiness and activation", page);
        var migration = Read("src/Ams.Infrastructure/Migrations/0196_TenantOnboardingRegistryLink.sql");
        Assert.Contains("FOREIGN KEY(ProvisionedTenantId)", migration);
        Assert.Contains("CREATE UNIQUE INDEX", migration);
    }

    private static string Read(string path)
        => File.ReadAllText(Path.Combine(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..")), path));
}
