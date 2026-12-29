using System.Text.RegularExpressions;
using Xunit;

namespace Ams.Application.Tests;

public sealed class Account360WorkflowContractTests
{
    private static string Root => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    private static string Page => File.ReadAllText(Path.Combine(Root, "src", "Ams.Web", "Components", "Pages", "Account360.razor"));

    [Fact]
    public void ModuleActions_UsePersistedRecordIdsAndExistingRoutes()
    {
        Assert.Contains("SubmissionId = submission.SubmissionId", Page);
        Assert.Contains("ClaimId = claim.ClaimId", Page);
        Assert.Contains("/submissions/{row.SubmissionId}", Page);
        Assert.Contains("/claims/{row.ClaimId}", Page);
        Assert.Contains("/accounts/{AccountId}/relationships", Page);
        Assert.DoesNotContain("endpoint is not available", Page);
    }

    [Fact]
    public void Dialogs_DoNotDismissFromBackdropClicks()
    {
        Assert.DoesNotContain(Regex.Matches(Page, "<div class=\"a360-modal-backdrop\"[^>]*>").Cast<Match>(), match => match.Value.Contains("@onclick="));
        Assert.Contains("Account load failed: @_loadError", Page);
        Assert.Contains("wasEditing ? \"Contact updated.\" : \"Contact added.\"", Page);
    }

    [Fact]
    public void RiskProfileAndKpis_HaveWorkingEntryPoints()
    {
        Assert.Contains("ResolveOptionName=\"@OptionName\"", Page);
        Assert.Contains("@onclick=\"() => SelectTab(KpiTab(label))\"", Page);
        Assert.Contains("href=\"/billing/accounts\"", Page);
        Assert.Contains("href=\"/commissions\"", Page);
    }

    [Fact]
    public void ContrastRules_ExcludeOnlyAccountHeaderChips()
    {
        var css = File.ReadAllText(Path.Combine(Root, "src", "Ams.Web", "wwwroot", "css", "enterprise.css"));
        Assert.Contains(":not(.ldd-ai-badge, .a360-sub-chip, .a360-account-pill)", css);
        var scoped = File.ReadAllText(Path.Combine(Root, "src", "Ams.Web", "Components", "Pages", "Account360.razor.css"));
        Assert.DoesNotContain("Header contrast normalization", scoped);
        Assert.DoesNotContain("minmax(10rem,1fr)", scoped);
    }
}
