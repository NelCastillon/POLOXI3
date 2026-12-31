using System.Security.Claims;

namespace Ams.Application.Common;

public static class AgencyDashboardAccess
{
    public const string Admin = "AgencyDashboardAdmin";
    public const string Renewals = "AgencyDashboardRenewals";
    public const string Claims = "AgencyDashboardClaims";
    public const string Billing = "AgencyDashboardBilling";

    public static bool Allows(ClaimsPrincipal user, string policy)
    {
        if (user.Identity?.IsAuthenticated != true) return false;
        if (user.IsInRole("TENANT_ADMIN") || user.IsInRole("SYSTEM_ADMIN")) return true;
        bool Has(string code) => user.HasClaim("permission", code);
        if (!Has("DASHBOARD_VIEW") && !Has("REPORT_VIEW")) return false;
        return policy switch
        {
            Renewals => Has("RENEWAL_VIEW") && Has("ACCOUNT_VIEW"),
            Claims => Has("CLAIM_VIEW"),
            Billing => (Has("BILLING_VIEW") || Has("BILLING_MANAGE")) && (Has("COMMISSION_VIEW") || Has("COMMISSION_MANAGE")),
            _ => false
        };
    }

    public static string PolicyForPath(string path) => path switch
    {
        "/tenant/dashboard/renewal-pipeline" => Renewals,
        "/tenant/dashboard/claims-summary" => Claims,
        "/tenant/dashboard/billing-summary" => Billing,
        _ => Admin
    };
}
