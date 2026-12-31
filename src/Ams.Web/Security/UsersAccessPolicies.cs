using System.Security.Claims;

namespace Ams.Web.Security;

public static class UsersAccessPolicies
{
    public const string Users = "UsersAccess.Users";
    public const string Audit = "UsersAccess.Audit";
    public const string Roles = "UsersAccess.Roles";
    public const string Permissions = "UsersAccess.Permissions";
    public const string Branches = "UsersAccess.Branches";
    public const string Teams = "UsersAccess.Teams";

    public static IReadOnlyCollection<string> All { get; } = [Users, Audit, Roles, Permissions, Branches, Teams];

    public static string? ForPath(string path) => path switch
    {
        "/users" or "/tenant/security/users" => Users,
        "/audit2" => Audit,
        "/roles" or "/tenant/security/roles" => Roles,
        "/tenant/security/perms" => Permissions,
        "/tenant/security/branches" => Branches,
        "/tenant/security/teams" => Teams,
        _ => null
    };

    public static bool Allows(ClaimsPrincipal user, string policy)
    {
        if (user.Identity?.IsAuthenticated != true || !All.Contains(policy)) return false;
        if (user.IsInRole("TENANT_ADMIN") || user.IsInRole("SYSTEM_ADMIN")) return true;
        bool Has(string code) => user.HasClaim("permission", code);
        return policy switch
        {
            Users => Has("USER_MANAGE"),
            Audit => Has("AUDIT_VIEW"),
            Roles => Has("ROLE_MANAGE"),
            Permissions or Teams => Has("PERMISSION_MANAGE"),
            Branches => Has("AGENCY_MANAGE") && Has("USER_MANAGE"),
            _ => false
        };
    }
}
