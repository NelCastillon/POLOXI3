using System.ComponentModel.DataAnnotations;
using Ams.Application.Features.Iam;
using Xunit;

namespace Ams.Application.Tests;

public sealed class UserManagementWorkflowTests
{
    [Fact]
    public void Invitation_ValidatesGeneratedEmailProperty()
    {
        Assert.Contains(Validate(new InviteManagedUserRequest("invalid", Guid.NewGuid())),
            error => error.MemberNames.Contains(nameof(InviteManagedUserRequest.Email)));
        Assert.Contains(Validate(new InviteManagedUserRequest(new string('a', 255), Guid.NewGuid())),
            error => error.MemberNames.Contains(nameof(InviteManagedUserRequest.Email)));
    }

    [Fact]
    public void Acceptance_RejectsInvalidTokenAndPasswordMismatch()
    {
        var request = new AcceptManagedUserInvitationRequest("invalid", "First", "Last", "valid-password", "different-password");
        var errors = Validate(request);
        Assert.Contains(errors, error => error.MemberNames.Contains(nameof(request.Token)));
        Assert.Contains(errors, error => error.ErrorMessage!.Contains("match", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Acceptance_RequiresNamesAndPasswordLength()
    {
        var errors = Validate(new AcceptManagedUserInvitationRequest(new string('A', 64), "", "", "short", "short"));
        Assert.Contains(errors, error => error.MemberNames.Contains("FirstName"));
        Assert.Contains(errors, error => error.MemberNames.Contains("LastName"));
        Assert.Contains(errors, error => error.MemberNames.Contains("Password"));
    }

    [Fact]
    public void Acceptance_AllowsValidRequest()
    {
        Assert.Empty(Validate(new AcceptManagedUserInvitationRequest(new string('A', 64), "First", "Last", "valid-password", "valid-password")));
    }

    [Fact]
    public void Page_UsesNativePopupsAndPersistedActions()
    {
        var page = Read("src/Ams.Web/Components/Pages/Iam/Users/UserList.razor");
        var popup = Read("src/Ams.Web/Components/Pages/Iam/Users/UserManagementPopup.razor");
        var script = Read("src/Ams.Web/Components/Pages/Iam/Users/UserManagementPopup.razor.js");
        Assert.Contains("<dialog", popup);
        Assert.Contains("showModal()", script);
        Assert.DoesNotContain("<AppModal", page);
        Assert.Contains("@onclick:stopPropagation=\"true\"", page);
        Assert.Contains("InviteManagedUserAsync", page);
        Assert.Contains("AssignManagedUserTeamAsync", page);
        Assert.Contains("ResetManagedUserMfaAsync", page);
        Assert.Contains("RevokeManagedUserSessionsAsync", page);
        Assert.Contains("aria-pressed", page);
    }

    [Fact]
    public void Editor_BlocksFailedLoadsAndSavesBranchAtomically()
    {
        var editor = Read("src/Ams.Web/Components/Pages/Iam/Users/UserEditDrawer.razor");
        Assert.Contains("_busy || _loading || _loadFailed", editor);
        Assert.Contains("user.TenantId != _tenantId", editor);
        Assert.Contains("UpdateBranch = true", editor);
        Assert.Contains("VisibleChanged=\"OnVisibilityChanged\"", editor);
        Assert.DoesNotContain("<AppCrudDrawer", editor);
    }

    [Fact]
    public void WorkflowRoutes_RequireAdminAndTenantBoundaries()
    {
        var controller = Read("src/Ams.Api/Controllers/UserManagementController.cs");
        Assert.Contains("Authorize(Roles = \"SYSTEM_ADMIN,TENANT_ADMIN\")", controller);
        Assert.Contains("AuthenticatedRequestContext.HasTenantAccess", controller);
        Assert.Contains("AuthenticatedRequestContext.GetUserId", controller);
        Assert.Contains("user.TenantId != tenantId", controller);
    }

    private static List<ValidationResult> Validate(object model)
    {
        var errors = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), errors, true);
        return errors;
    }

    private static string Read(string path)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ams.sln"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory!.FullName, path));
    }
}
