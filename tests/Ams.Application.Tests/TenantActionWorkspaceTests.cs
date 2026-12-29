using System.ComponentModel.DataAnnotations;
using Ams.Application.Features.TenantFeatures;
using Xunit;

namespace Ams.Application.Tests;

public sealed class TenantActionWorkspaceTests
{
    [Fact]
    public void RegistryActionsUseExistingTenantRoutesAndExplicitConfirmations()
    {
        var page = Read("src/Ams.Web/Components/Pages/Platform/Tenants/TenantList.razor");
        Assert.Contains("<details class=\"tl-action-menu\">", page);
        Assert.Contains("/tenant/subscription/features?tenantId={row.TenantId}", page);
        Assert.DoesNotContain("/platform/features?tenantId=", page);
        Assert.Contains("/tenant/subscription?tenantId={row.TenantId}", page);
        Assert.Contains("/tenant/subscription/usage?tenantId={row.TenantId}", page);
        Assert.Contains("<TenantLifecycleDialog", page);
        Assert.Contains("OnConfirm=\"ExecuteSuspendAsync\"", page);
        Assert.Contains("Impersonation unavailable", page);
    }

    [Fact]
    public void FeatureWorkspaceRequiresConfirmationAndUsesNativeDialogs()
    {
        var page = Read("src/Ams.Web/Components/Pages/Platform/Features/TenantFeatures.razor");
        Assert.Contains("Authorize(Roles = \"SYSTEM_ADMIN\")", page);
        Assert.Contains("OpenDialog(item, \"toggle\")", page);
        Assert.Contains("OpenDialog(item, \"reset\")", page);
        Assert.Contains("class=\"um-modal-header\"", page);
        Assert.Contains("class=\"um-modal-footer\"", page);
        Assert.Contains("<ValidationMessage For=\"() => _form.EffectiveEndUtc\" class=\"text-danger\"", page);
        Assert.DoesNotContain("<AppModal", page);
        Assert.DoesNotContain("_sourceTypeOptions", page);
    }

    [Fact]
    public void DestinationsRetainTenantScopeAndAvoidInventedUsageTotals()
    {
        var usage = Read("src/Ams.Web/Components/Pages/Platform/Tenants/TenantRecordedUsage.razor");
        Assert.Contains("GetUsageEventsAsync(tenantId: TenantId", usage);
        Assert.Contains("does not mean zero consumption", usage);
        Assert.DoesNotContain("GetPlatformUsageAsync", usage);
        var subscriptions = Read("src/Ams.Web/Components/Pages/Platform/Commercial/SubscriptionList.razor");
        Assert.Contains("SupplyParameterFromQuery", subscriptions);
        Assert.Contains("tenantId: TenantId", subscriptions);
        Assert.Contains("<TenantActionModal", subscriptions);
    }

    [Fact]
    public void FeatureRepositoryMatchesLiveSchemaAndPreservesSoftDelete()
    {
        var sql = Read("src/Ams.Infrastructure/Persistence/Repositories/TenantFeatureRepository.cs");
        Assert.Contains("tf.EffectiveStartDate AS EffectiveStartUtc", sql);
        Assert.Contains("tf.EffectiveEndDate AS EffectiveEndUtc", sql);
        Assert.DoesNotContain("f.DefaultEnabled", sql);
        Assert.DoesNotContain("f.Module", sql);
        Assert.DoesNotContain("DELETE FROM Core.TenantFeature", sql);
        Assert.Contains("SET IsDeleted = 1", sql);
    }

    [Fact]
    public void FeatureRequestRejectsInvalidDatabaseLengthsAndDates()
    {
        var request = new OverrideTenantFeatureRequest { FeatureCode = new string('A', 100), EffectiveStartUtc = new DateTime(2026, 1, 2), EffectiveEndUtc = new DateTime(2026, 1, 2) };
        Validator.ValidateObject(request, new(request), true);
        request.FeatureCode += "A";
        Assert.Throws<ValidationException>(() => Validator.ValidateObject(request, new(request), true));
        request.FeatureCode = "FEATURE";
        request.EffectiveEndUtc = request.EffectiveStartUtc.Value.AddDays(-1);
        Assert.Throws<ValidationException>(() => Validator.ValidateObject(request, new(request), true));
    }

    [Fact]
    public void ExistingSubscriptionHostAndSidebarPreserveSelectedAgency()
    {
        var host = Read("src/Ams.Web/Components/Pages/TenantSubscriptionSettings.razor");
        Assert.Contains("SupplyParameterFromQuery(Name = \"tenantId\")", host);
        Assert.Contains("actor.RoleCodes.Contains(\"SYSTEM_ADMIN\"", host);
        Assert.Contains("PlatformTenantId=\"PlatformTenantId\"", host);
        Assert.Contains("ContextUrl(module.Url)", host);
        Assert.DoesNotContain("184 / 250", host);
        Assert.DoesNotContain("72%", host);
        var sidebar = Read("src/Ams.Web/Components/Layout/NavSidebar.razor");
        Assert.Contains("SubscriptionContextUrl(item.Url)", sidebar);
        Assert.Contains("IsSubscriptionPage(current.AbsolutePath)", sidebar);
        foreach (var name in new[] { "Overview", "Features", "Usage", "Storage", "Seats", "Billing" })
            Assert.Contains("<TenantSubscriptionSettings", Read($"src/Ams.Web/Components/Pages/TenantSubscription{name}.razor"));
    }

    [Fact]
    public void SharedManagersScopeAllMutationsAndConfirmWorkflowRemoval()
    {
        var configuration = Read("src/Ams.Web/Components/Shared/SubscriptionConfigManager.razor");
        Assert.Contains("TenantId = PlatformTenantId ?? actor.TenantId", configuration);
        Assert.Contains("platformTenantId:PlatformTenantId", configuration);
        var workflow = Read("src/Ams.Web/Components/Shared/SubscriptionSettingsWorkflowManager.razor");
        Assert.Contains("ConfirmDelete(item.WorkflowItemId)", workflow);
        Assert.Contains("platformTenantId: PlatformTenantId, pageCode: PageCode", workflow);
    }

    private static string Read(string path)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        return File.ReadAllText(Path.Combine(root, path));
    }

    [Fact]
    public void TenantAuditDisplaysDatabaseResolvedUserNamesWithoutActorIds()
    {
        var page = Read("src/Ams.Web/Components/Pages/Platform/Tenants/TenantDetail.razor");
        Assert.Contains("<th>User name</th>", page);
        Assert.Contains("entry.PerformedByName", page);
        Assert.Contains("User unavailable", page);
        Assert.DoesNotContain("<th>Actor ID</th>", page);
        Assert.DoesNotContain("entry.PerformedByUserId?.ToString()", page);
        var sql = Read("src/Ams.Infrastructure/Persistence/Repositories/AuditRepository.cs");
        Assert.Contains("u.UserId = Audit.AuditLog.PerformedByUserId", sql);
        Assert.Contains("u.TenantId = Audit.AuditLog.TenantId", sql);
        Assert.Contains("LTRIM(RTRIM(u.FullName))", sql);
        Assert.Contains("AS PerformedByName", sql);
        Assert.Contains("hasSoftDelete: false", sql);
    }

    [Fact]
    public void TenantDetailHasMatchingPremiumScopedStyles()
    {
        var page = Read("src/Ams.Web/Components/Pages/Platform/Tenants/TenantDetail.razor");
        var css = Read("src/Ams.Web/Components/Pages/Platform/Tenants/TenantDetail.razor.css");
        foreach (var selector in new[] { ".td-kpis", ".td-kpi", ".td-tabs", ".td-facts", ".td-overview", ".td-dossier", ".td-readiness", ".td-table-scroll" })
            Assert.Contains(selector, css);
        Assert.Contains("td-hero-emblem", page);
        Assert.Contains("td-dossier", page);
        Assert.Contains("td-readiness", page);
        Assert.Contains("TabIcon(tab.Key)", page);
        Assert.Contains("SelectTabAsync(\"users\")", page);
        Assert.Contains("GetPlatformTenantUsersAsync", page);
        Assert.DoesNotContain("<AppDetailTabs", page);
        Assert.DoesNotContain(":root", css);
        Assert.DoesNotContain("!important", css);
        Assert.DoesNotContain(".e-grid", css);
        Assert.Contains("@media (max-width: 750px)", css);
    }

    [Fact]
    public void TenantDomainSqlDoesNotReferenceUnsupportedNotesColumn()
    {
        var sql = Read("src/Ams.Infrastructure/Persistence/Repositories/TenantDomainRepository.cs");
        Assert.DoesNotContain("CreatedByUserId, Notes", sql);
        Assert.DoesNotContain("d.Notes", sql);
        Assert.DoesNotContain("RedirectTarget, Notes", sql);
        Assert.DoesNotContain("Notes           =", sql);
        Assert.Contains("Domain notes are not supported by the database schema.", sql);
        var page = Read("src/Ams.Web/Components/Pages/Platform/Tenants/TenantDomains.razor");
        Assert.DoesNotContain("@bind-Value=\"_addForm.Notes\"", page);
        Assert.DoesNotContain("@bind-Value=\"_redirectNotes\"", page);
    }
}
