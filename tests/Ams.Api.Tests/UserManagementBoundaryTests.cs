using System.ComponentModel.DataAnnotations;
using Ams.Api.Controllers;
using Ams.Application.Features.Iam;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Ams.Api.Tests;

public sealed class UserManagementBoundaryTests
{
    [Theory]
    [InlineData("SecurePassword42!", true)]
    [InlineData("DifferentPassword42!", false)]
    public void Acceptance_ValidatesInMvcAndService(string confirmation, bool valid)
    {
        var request = new AcceptManagedUserInvitationRequest(new string('A', 64), "First", "Last", "SecurePassword42!", confirmation);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControllers();
        using var provider = services.BuildServiceProvider();
        var context = new ActionContext(new DefaultHttpContext { RequestServices = provider }, new RouteData(), new ActionDescriptor());
        provider.GetRequiredService<IObjectModelValidator>().Validate(context, null, string.Empty, request);
        Assert.Equal(valid, context.ModelState.IsValid);
        Assert.Equal(valid, Validator.TryValidateObject(request, new ValidationContext(request), [], true));
    }

    [Fact]
    public void Acceptance_IsOnlyAnonymousActionAndRateLimited()
    {
        var controller = typeof(UserManagementController);
        Assert.Equal("SYSTEM_ADMIN,TENANT_ADMIN", Assert.Single(controller.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()).Roles);
        foreach (var method in controller.GetMethods().Where(m => m.DeclaringType == controller))
        {
            if (method.Name == nameof(UserManagementController.Accept))
            {
                Assert.Single(method.GetCustomAttributes(typeof(AllowAnonymousAttribute), true));
                Assert.Equal("PublicOnboarding", Assert.Single(method.GetCustomAttributes(typeof(EnableRateLimitingAttribute), true).Cast<EnableRateLimitingAttribute>()).PolicyName);
            }
            else Assert.Empty(method.GetCustomAttributes(typeof(AllowAnonymousAttribute), true));
        }
    }

    [Fact]
    public void GenericAudit_ExcludesSecretBearingWorkflowRequests()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var source = File.ReadAllText(Path.Combine(root, "src/Ams.Api/Filters/EntityAuditActionFilter.cs"));
        Assert.Contains("\"UserManagement\"", source);
    }
}
