using System.ComponentModel.DataAnnotations;
using Ams.Application.Features.Tenants;
using Xunit;

namespace Ams.Application.Tests;

public sealed class TenantOnboardingSafetyTests
{
    [Theory]
    [InlineData("DedicatedDatabase")]
    [InlineData("DedicatedStamp")]
    [InlineData("Premium")]
    public void CreationRejectsUnsupportedIsolation(string isolation)
    {
        var request = ValidRequest();
        request.IsolationMode = isolation;
        Assert.Throws<ValidationException>(() => Validator.ValidateObject(request, new(request), true));
    }

    [Fact]
    public void CreationMatchesTenantColumnLengths()
    {
        var request = ValidRequest();
        Validator.ValidateObject(request, new(request), true);
        request.TenantCode = new string('A', 51);
        Assert.Throws<ValidationException>(() => Validator.ValidateObject(request, new(request), true));
    }

    [Fact]
    public void ReadinessRequiresNoBlockers()
    {
        Assert.False(new TenantReadinessDto(Guid.NewGuid(), ["Administrator missing"]).IsReady);
        Assert.True(new TenantReadinessDto(Guid.NewGuid(), []).IsReady);
    }

    [Fact]
    public void CreationDoesNotActivateOrCallMissingProvisioningProcedure()
    {
        var source = Read("src/Ams.Infrastructure/Persistence/Repositories/TenantRepository.cs");
        var creation = source[source.IndexOf("public async Task<Guid> CreateAsync", StringComparison.Ordinal)..source.IndexOf("private const string ReadinessSql", StringComparison.Ordinal)];
        Assert.Contains("'Provisioning'", creation);
        Assert.Contains("@TimeZoneId, 0", creation);
        Assert.DoesNotContain("EXEC Submissions.EnsureTenantBindWorkflowConfiguration", creation);
        Assert.Contains("request.CreatedByUserId", creation);
    }

    [Fact]
    public void ActivationChecksReadinessInsideTransactionAndPreventsStatusBypass()
    {
        var source = Read("src/Ams.Infrastructure/Persistence/Repositories/TenantRepository.cs");
        Assert.Contains("System.Data.IsolationLevel.Serializable", source);
        Assert.Contains("WITH(UPDLOCK,HOLDLOCK)", source);
        Assert.Contains("currentStatus == \"Provisioning\" && statusCode == \"Suspended\"", source);
        Assert.Contains("currentStatus == \"Terminated\"", source);
        Assert.Contains("Tenant activation blocked:", source);
        Assert.Contains("new CommandDefinition(ReadinessSql, new { Id = id }, transaction", source);
        Assert.Contains("ur.TenantId=u.TenantId", source);
        Assert.Contains("c.TenantId=g.TenantId", source);
    }

    [Fact]
    public void WizardNeverFabricatesProvisioningDomainOrDraftSuccess()
    {
        var source = Read("src/Ams.Web/Components/Pages/Platform/Tenants/TenantProvisioning.razor");
        Assert.DoesNotContain("Random.Shared", source);
        Assert.DoesNotContain("_form.DomainVerified = true", source);
        Assert.DoesNotContain("provisioned successfully!", source);
        Assert.DoesNotContain("Draft saved at step", source);
        Assert.Contains("GetTenantReadinessAsync", source);
        Assert.Contains("onboarding is incomplete", source);
    }

    private static CreateTenantRequest ValidRequest() => new()
    {
        TenantCode = "TEST", TenantName = "Validation only", PlanCode = "TEST", RegionCode = "TEST", IsolationMode = "Shared"
    };

    [Fact]
    public void ReviewDialogIsolatesTwoColumnLayoutFromSharedFormGrid()
    {
        var page = Read("src/Ams.Web/Components/Pages/Platform/Tenants/TenantOnboardingReview.razor");
        var css = Read("src/Ams.Web/Components/Pages/Platform/Tenants/TenantOnboardingReview.razor.css");
        Assert.Contains("<div class=\"um-form-grid\"><div class=\"um-field--full or-review-grid\">", page);
        Assert.DoesNotContain("class=\"um-form-grid or-review-grid\"", page);
        Assert.DoesNotContain("<label class=\"or-approval", page);
        Assert.Contains("<label for=\"review-approval\">", page);
        Assert.Contains("@bind-Value=\"_review.Approve\"", page);
        Assert.Contains("or-approval-copy", css);
        Assert.Contains("grid-template-columns: minmax(0, .85fr) minmax(0, 1.35fr)", css);
        Assert.DoesNotContain("!important", css);
    }

    private static string Read(string file)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        return File.ReadAllText(Path.Combine(root, file));
    }
}
