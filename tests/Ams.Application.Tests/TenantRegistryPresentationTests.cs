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
        foreach (var filter in new[] { "all", "Provisioning", "Active", "Suspended", "Terminated", "users", "dedicated" })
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
        Assert.Contains("row.LegalName", page);
        Assert.Contains("@row.TenantId", page);
        Assert.Contains("x.TenantId.ToString().Contains", page);
        Assert.Contains("newRows.Count == 0", page);
        Assert.Contains("Approval does not provision a tenant", page);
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
        Assert.Contains("No login access is granted.", page);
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
    public void OnboardingLaunchRequiresConfirmationBeforeNavigation()
    {
        var page = Read("TenantOnboardingReview.razor");
        Assert.Contains("@if (_confirmLaunch)", page);
        Assert.Contains("@onclick=\"ConfirmLaunch\"", page);
        Assert.Contains("@onclick=\"CancelLaunch\"", page);
        Assert.Contains("@onclick=\"ContinueToLaunch\"", page);
        Assert.Contains("Continue to agency setup?", page);
        Assert.Contains("@_selected.AgencyName", page);
        Assert.Contains("@_selected.AdministratorEmail", page);
        Assert.Contains("WHAT HAS HAPPENED", page);
        Assert.Contains("WHAT TO DO NEXT", page);
        Assert.Contains("It does not send an invitation, generate credentials, change setup or activate agency access.", page);
        Assert.DoesNotContain("href=\"@($\"/platform/tenants/{tenantId}/launch\")\"", page);

        var confirmation = page[page.IndexOf("private void ConfirmLaunch()", StringComparison.Ordinal)..page.IndexOf("private void CancelLaunch()", StringComparison.Ordinal)];
        Assert.Contains("_selected?.StatusCode != \"Approved\"", confirmation);
        Assert.Contains("_selected.ProvisionedTenantId is null", confirmation);
        Assert.DoesNotContain("Nav.NavigateTo", confirmation);
        Assert.DoesNotContain("Api.", confirmation);

        var continuation = page[page.IndexOf("private async Task ContinueToLaunch()", StringComparison.Ordinal)..page.IndexOf("private async Task ReviewAsync()", StringComparison.Ordinal)];
        Assert.Contains("if (!_confirmLaunch || _saving", continuation);
        Assert.Contains("_selected.ProvisionedTenantId is not Guid tenantId", continuation);
        Assert.Contains("await DismissReviewAsync();", continuation);
        Assert.Contains("Nav.NavigateTo($\"/platform/tenants/{tenantId}/launch\")", continuation);
        Assert.DoesNotContain("Api.", continuation);
    }

    [Fact]
    public void OnboardingLaunchConfirmationPreservesFocusAndUsesIsolatedThemeStyles()
    {
        var page = Read("TenantOnboardingReview.razor");
        Assert.Contains("aria-labelledby=\"handoff-title\" aria-describedby=\"handoff-description\"", page);
        Assert.Contains("id=\"handoff-title\" tabindex=\"-1\" @ref=\"_handoffHeading\"", page);
        Assert.Contains("await _handoffHeading.FocusAsync()", page);
        Assert.Contains("await _launchTrigger.FocusAsync()", page);
        Assert.Contains("if (_confirmLaunch) CancelLaunch();", page);
        Assert.Contains("_confirmLaunch = _focusHandoff = _restoreLaunchFocus = false;", page);

        var css = Read("TenantOnboardingReview.razor.css");
        Assert.Contains(".or-handoff-grid { display: grid;", css);
        Assert.Contains("background: var(--or-ground)", css);
        Assert.Contains(".or-handoff-footer .um-btn-ghost { background: var(--or-card); color: var(--or-text);", css);
        Assert.Contains(".or-handoff-grid, .or-handoff-summary { grid-template-columns: minmax(0, 1fr)", css);
        Assert.DoesNotContain("!important", css);
    }

    [Fact]
    public void AgencyLaunchKeepsValidationWithoutRequiredMessageOutput()
    {
        var page = Read("TenantOnboardingLaunch.razor");
        Assert.Contains("<DataAnnotationsValidator />", page);
        Assert.Contains("OnValidSubmit=\"SetupAsync\"", page);
        Assert.Contains("@bind-Value=\"_form.BranchName\"", page);
        Assert.Contains("@bind-Value=\"_form.BranchCode\"", page);
        Assert.DoesNotContain("<ValidationSummary", page);
        Assert.DoesNotContain("<ValidationMessage", page);
    }

    [Fact]
    public void AgencyInvitationUsesPremiumTopLayerConfirmationAndPreservesActivationBoundary()
    {
        var page = Read("TenantOnboardingLaunch.razor");
        Assert.Contains("<dialog @ref=\"_dialog\"", page);
        Assert.Contains("aria-labelledby=\"launch-confirm-title\" aria-describedby=\"launch-confirm-description\"", page);
        Assert.Contains("um-modal-header launch-dialog-header", page);
        Assert.Contains("um-modal-body launch-dialog-body", page);
        Assert.Contains("um-modal-footer launch-dialog-footer", page);
        Assert.Contains("@_tenant?.TenantName", page);
        Assert.Contains("Login remains disabled", page);
        Assert.Contains("Invitation is not activation.", page);
        Assert.Contains("Any previous unaccepted invitation is invalidated.", page);
        Assert.Contains("Send invitation", page);
        Assert.Contains("if (args.Key == \"Escape\" && !_busy)", page);
        Assert.Contains("if (_busy || (!_confirmIssue && _revoke is null)) return", page);
        Assert.Contains("_invitationError = $\"Invitation failed: {ex.Message}\"", page);
        Assert.Contains("await CancelConfirm();", page);
        Assert.DoesNotContain("um-modal-overlay", page);

        var script = Read("TenantOnboardingLaunch.razor.js");
        Assert.Contains("dialog.showModal()", script);
        Assert.Contains("dialog.close()", script);
        Assert.Contains("event.preventDefault()", script);

        var css = Read("TenantOnboardingLaunch.razor.css");
        Assert.Contains(".launch-dialog::backdrop", css);
        Assert.Contains("var(--surface-card", css);
        Assert.Contains("var(--text-primary", css);
        Assert.Contains("position: sticky; bottom: 0", css);
        Assert.Contains("@media (max-width: 700px)", css);
        Assert.Contains("prefers-reduced-motion", css);
        Assert.DoesNotContain("!important", css);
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
