using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace Ams.Api.Tests;

public sealed class ChatIntakeSecurityTests
{
    private static readonly string[] ReadPermissions = ["ACCOUNT_VIEW", "OPPORTUNITY_VIEW", "SUBMISSION_VIEW", "POLICY_VIEW"];

    [Theory]
    [InlineData("ACCOUNT_VIEW")]
    [InlineData("OPPORTUNITY_VIEW")]
    [InlineData("SUBMISSION_VIEW")]
    [InlineData("POLICY_VIEW")]
    public void CandidateAccess_RequiresEveryRecordDomain(string missing)
    {
        var user = User(ReadPermissions.Where(permission => permission != missing).ToArray());
        Assert.False(ChatIntakeAccess.CanReadRecords(user));
    }

    [Fact]
    public void CandidateAccess_RequiresTenantEvenForAdministrator()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "TENANT_ADMIN")], "Test"));
        Assert.False(ChatIntakeAccess.CanReadRecords(user));
        Assert.True(ChatIntakeAccess.CanReadRecords(User(ReadPermissions)));
    }

    [Fact]
    public void Creation_UsesConfiguredManagementPermissions()
    {
        Assert.False(ChatIntakeAccess.CanCreateAccount(User(ReadPermissions)));
        Assert.False(ChatIntakeAccess.CanCreateOpportunity(User(ReadPermissions)));
        Assert.True(ChatIntakeAccess.CanCreateAccount(User("CRM.ACCOUNTS.MANAGE")));
        Assert.True(ChatIntakeAccess.CanCreateOpportunity(User("CRM.OPPORTUNITIES.MANAGE")));
    }

    [Fact]
    public void Controller_ProtectsAllDraftsAndRequiresPromoteForCreation()
    {
        Assert.NotEmpty(typeof(ChatIntakeController).GetCustomAttributes(typeof(ChatIntakeRecordAccessAttribute), true));
        var method = typeof(ChatIntakeController).GetMethod(nameof(ChatIntakeController.Create))!;
        Assert.Contains(method.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>(),
            attribute => attribute.Policy == DocumentIntakePolicies.Promote);
    }

    private static ClaimsPrincipal User(params string[] permissions)
        => new(new ClaimsIdentity(permissions.Select(permission => new Claim("permission", permission))
            .Append(new Claim("tenant_id", Guid.NewGuid().ToString())), "Test"));
}
