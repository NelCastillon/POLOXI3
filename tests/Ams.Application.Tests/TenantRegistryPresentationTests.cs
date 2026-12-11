using Xunit;

namespace Ams.Application.Tests;

public sealed class TenantRegistryPresentationTests
{
    [Fact]
    public void RegistryUsesNativeResponsiveControlsAndRealTenantOptions()
    {
        var page = Read("TenantList.razor");
        Assert.Contains("<table class=\"tl-table\">", page);
        Assert.Contains("@bind:event=\"oninput\"", page);
        Assert.Contains("Options(_all.Select(x => x.PlanCode))", page);
        Assert.Contains("Options(_all.Select(x => x.RegionCode))", page);
        Assert.DoesNotContain("<AppFilterPanel", page);
        Assert.DoesNotContain("<AppMetricCard", page);
        Assert.DoesNotContain("Storage Used", page);
        Assert.DoesNotContain("Billing Status", page);
        Assert.DoesNotContain("new(\"Starter\"", page);
    }

    [Fact]
    public void RegistryFiltersKpisAndPreservesConfirmationBoundaries()
    {
        var page = Read("TenantList.razor");
        foreach (var filter in new[] { "all", "Active", "Suspended", "Terminated", "users", "dedicated" })
            Assert.Contains($"SetKpi(\"{filter}\")", page);
        Assert.Contains("q.Where(x => x.ActiveUsers > 0)", page);
        Assert.Contains("q.Where(x => x.IsolationMode != \"Shared\")", page);
        Assert.Contains("OnConfirm=\"ExecuteSuspendAsync\"", page);
        Assert.Contains("OnConfirm=\"ExecuteTerminateAsync\"", page);
        Assert.Contains("@onclick:stopPropagation=\"true\"", page);
        Assert.Contains("Unable to load tenants: {ex.Message}", page);
        Assert.Contains("tenants.Count >= result.TotalCount", page);
        Assert.DoesNotContain("Export initiated", page);
        Assert.DoesNotContain("Session is fully audited", page);
    }

    [Fact]
    public void RegistryStylesAreIsolatedResponsiveAndThemeAware()
    {
        var css = Read("TenantList.razor.css");
        Assert.Contains("var(--surface-card", css);
        Assert.Contains("var(--text-primary", css);
        Assert.Contains("@media (max-width: 700px)", css);
        Assert.Contains(".tl-filter-main", css);
        Assert.Contains(".tl-kpi--active", css);
        Assert.Contains("@keyframes um-shake", css);
        Assert.DoesNotContain("!important", css);
        Assert.DoesNotContain(":root", css);
    }

    private static string Read(string name)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        return File.ReadAllText(Path.Combine(root, "src/Ams.Web/Components/Pages/Platform/Tenants", name));
    }

    [Fact]
    public void OnboardingQueueUsesPersistedRecordsAndExplicitReviewEligibility()
    {
        var page = Read("TenantOnboardingReview.razor");
        Assert.Contains("Authorize(Roles = \"SYSTEM_ADMIN\")", page);
        Assert.Contains("await Api.GetTenantOnboardingRequestsAsync()", page);
        Assert.Contains("_items.Select(x => x.StatusCode).Distinct()", page);
        Assert.Contains("private bool CanReview => _selected?.StatusCode == \"PendingApproval\"", page);
        Assert.Contains("_selected is null || !CanReview", page);
        Assert.Contains("@bind:event=\"oninput\"", page);
        Assert.Contains("Latest 200 requests", page);
        foreach (var filter in new[] { "", "PendingApproval", "PendingVerification", "Approved" })
            Assert.Contains($"SetStatus(\"{filter}\")", page);
        Assert.Contains("@onclick:stopPropagation=\"true\"", page);
        Assert.Contains("No tenant access granted", page);
        Assert.Contains("_reviewError = $\"Review failed: {ex.Message}\"", page);
        Assert.Contains("if (_saving) return", page);
        Assert.Contains("<InputCheckbox id=\"review-approval\"", page);
        Assert.Contains("Confirm rejection", page);
        Assert.Contains("Confirm approval", page);
        Assert.DoesNotContain("CreateTenantAsync", page);
    }

    [Fact]
    public void OnboardingReviewKeepsDecisionVisibleAndStylesPageLocally()
    {
        var css = Read("TenantOnboardingReview.razor.css");
        Assert.Contains("var(--surface-card", css);
        Assert.Contains("var(--text-primary", css);
        Assert.Contains("grid-template-columns: repeat(4, minmax(0, 1fr))", css);
        Assert.Contains("width: min(calc(100vw - 48px), 1060px)", css);
        Assert.Contains(".or-dialog .um-modal-footer { position: sticky; bottom: 0", css);
        Assert.Contains(".or-dossier { order: 2; }", css);
        Assert.Contains("@media (max-width: 700px)", css);
        Assert.Contains("@keyframes um-shake", css);
        Assert.DoesNotContain("!important", css);
        Assert.DoesNotContain(":root", css);
    }

    [Fact]
    public void OnboardingActionsOpenTopLayerDialogInsteadOfInlinePanel()
    {
        var page = Read("TenantOnboardingReview.razor");
        Assert.Contains("<div class=\"or-dialog-host\">", page);
        Assert.Contains("or-dossier-facts", page);
        Assert.Contains("or-notes-field", page);
        Assert.Contains("or-approval--selected", page);
        Assert.Contains("DECISION ON SUBMIT", page);
        Assert.Contains("<dialog @ref=\"_dialog\"", page);
        Assert.Contains("OnAfterRenderAsync", page);
        Assert.Contains("InvokeVoidAsync(\"show\", _dialog)", page);
        Assert.Contains("if (!_saving) await DismissReviewAsync()", page);
        Assert.DoesNotContain("um-modal-overlay or-overlay", page);
        var script = Read("TenantOnboardingReview.razor.js");
        Assert.Contains("dialog.showModal()", script);
        Assert.Contains("dialog.close()", script);
        Assert.Contains("event.preventDefault()", script);
        var css = Read("TenantOnboardingReview.razor.css");
        Assert.Contains(".or-dialog::backdrop", css);
        Assert.Contains(".or-dialog .or-review-grid", css);
        Assert.Contains(".or-notes-field ::deep textarea", css);
        Assert.Contains(".or-dialog-security", css);
        Assert.Contains("prefers-reduced-motion", css);
    }
}
