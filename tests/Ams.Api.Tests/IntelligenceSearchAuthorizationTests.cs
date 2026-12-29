using System.Security.Claims;
using System.Reflection;
using System.Text.Json;
using Ams.Api.Controllers;
using Ams.Api.Filters;
using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Intelligence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Xunit;

namespace Ams.Api.Tests;

public sealed class IntelligenceSearchAuthorizationTests
{
    [Theory]
    [InlineData("TENANT_ADMIN")]
    [InlineData("tenant_admin")]
    [InlineData("Tenant_Admin")]
    public async Task TenantAdministrator_CanSearchWithTheSamePermissionScope(string role)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "Test"));

        Assert.True(await CanSearchAsync(user));
        Assert.Contains("NAV_ALL", AuthenticatedRequestContext.GetGrantedPermissions(user));
    }

    [Fact]
    public async Task ExplicitSearchPermission_IsCaseInsensitive()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("permission", "INTELLIGENCE.SEARCH")], "Test"));

        Assert.True(await CanSearchAsync(user));
        Assert.DoesNotContain("NAV_ALL", AuthenticatedRequestContext.GetGrantedPermissions(user));
    }

    [Theory]
    [InlineData("CSR", "Test")]
    [InlineData("ADMINISTRATOR", "Test")]
    [InlineData("TENANT_ADMIN", null)]
    public async Task UnprivilegedOrUnauthenticatedUsers_CannotSearch(string role, string? authenticationType)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], authenticationType));

        Assert.False(await CanSearchAsync(user));
        Assert.DoesNotContain("NAV_ALL", AuthenticatedRequestContext.GetGrantedPermissions(user));
    }

    [Theory]
    [InlineData(nameof(IntelligenceController.QuickSearchFastPath))]
    [InlineData(nameof(IntelligenceController.QuickSearchIntelligentFallback))]
    public async Task QuickSearch_UsesAuthenticatedScopeAfterTenantBoundary(string action)
    {
        var tenant = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var user = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("tenant_id", tenant.ToString()),
            new Claim(ClaimTypes.NameIdentifier, actor.ToString()),
            new Claim("permission", IntelligencePolicies.Search)
        ], "Test"));
        var http = new DefaultHttpContext { User = user };
        var service = DispatchProxy.Create<IIntelligenceService, SearchServiceProxy>();
        var controller = new IntelligenceController(service) { ControllerContext = new ControllerContext { HttpContext = http } };
        var method = typeof(IntelligenceController).GetMethod(action)!;
        var input = JsonSerializer.Deserialize(
            """{"query":"moore","maximumResults":8,"correlationId":"test","tenantId":"00000000-0000-0000-0000-000000000001","userId":"00000000-0000-0000-0000-000000000002","grantedPermissions":["NAV_ALL"]}""",
            method.GetParameters()[0].ParameterType, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var context = new ActionExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), [],
            new Dictionary<string, object?> { ["request"] = input }, controller);
        IActionResult? result = null;

        await new TenantBoundaryActionFilter().OnActionExecutionAsync(context, async () =>
        {
            result = await (Task<IActionResult>)method.Invoke(controller, [input, CancellationToken.None])!;
            return new ActionExecutedContext(context, [], controller);
        });

        Assert.Null(context.Result);
        Assert.IsType<OkObjectResult>(result);
        var request = Assert.IsType<QuickSearchRequest>(((SearchServiceProxy)(object)service).Request);
        Assert.Equal(tenant, request.TenantId);
        Assert.Equal(actor, request.UserId);
        Assert.Equal("moore", request.Query);
        Assert.Equal(IntelligencePolicies.Search, Assert.Single(request.GrantedPermissions));
    }

    public class SearchServiceProxy : DispatchProxy
    {
        public QuickSearchRequest? Request { get; private set; }

        protected override object Invoke(MethodInfo? method, object?[]? args)
        {
            Request = Assert.IsType<QuickSearchRequest>(args![0]);
            var response = new QuickSearchResponse(Guid.NewGuid(), Request.Query, [], 0);
            return method?.Name == nameof(IIntelligenceService.QuickSearchFastPathAsync)
                ? Task.FromResult(new QuickSearchFastPathResponse(response, false))
                : Task.FromResult(response);
        }
    }

    private static async Task<bool> CanSearchAsync(ClaimsPrincipal user)
    {
        var context = new AuthorizationHandlerContext([new IntelligencePermissionRequirement(IntelligencePolicies.Search)], user, null);
        await new IntelligencePermissionAuthorizationHandler().HandleAsync(context);
        return context.HasSucceeded;
    }
}
