using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Ams.Api.Security;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ChatIntakeRecordAccessAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (!ChatIntakeAccess.CanReadRecords(context.HttpContext.User))
            context.Result = new ForbidResult();
    }
}

public static class ChatIntakeAccess
{
    public static bool CanReadRecords(ClaimsPrincipal user)
        => AuthenticatedRequestContext.GetTenantId(user) is Guid tenantId
            && AuthenticatedRequestContext.HasTenantAccess(user, tenantId)
            && HasAny(user, "ACCOUNT_VIEW", "CRM.ACCOUNTS.READ", "CRM.ACCOUNTS.MANAGE")
            && HasAny(user, "OPPORTUNITY_VIEW", "CRM.OPPORTUNITIES.READ", "CRM.OPPORTUNITIES.MANAGE")
            && HasAny(user, "SUBMISSION_VIEW")
            && HasAny(user, "POLICY_VIEW", "POLICY.POLICIES.READ", "POLICY.POLICIES.MANAGE");

    public static bool CanCreateAccount(ClaimsPrincipal user)
        => HasAny(user, "CRM.ACCOUNTS.MANAGE", "ACCOUNT_CONFIG_MANAGE");

    public static bool CanCreateOpportunity(ClaimsPrincipal user)
        => HasAny(user, "CRM.OPPORTUNITIES.MANAGE");
    public static bool CanLinkDocuments(ClaimsPrincipal user)
        => HasAny(user, "DMS.DOCUMENTS.READ", "DOCUMENT_VIEW", "DMS.DOCUMENTS.MANAGE")
            && HasAny(user, "DMS.DOCUMENTS.UPDATE", "DMS.DOCUMENTS.MANAGE");

    private static bool HasAny(ClaimsPrincipal user, params string[] permissions)
    {
        var granted = AuthenticatedRequestContext.GetGrantedPermissions(user);
        return granted.Contains("NAV_ALL") || permissions.Any(permission => granted.Contains(permission, StringComparer.OrdinalIgnoreCase));
    }
}
