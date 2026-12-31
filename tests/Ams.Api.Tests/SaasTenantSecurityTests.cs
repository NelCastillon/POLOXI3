using System.Security.Claims;
using System.Security.Cryptography;
using Ams.Api.Controllers;
using Ams.Api.Filters;
using Ams.Api.Security;
using Ams.Application.Common.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Xunit;

namespace Ams.Api.Tests;

public sealed class SaasTenantSecurityTests
{
    [Fact]
    public void AccessTokens_AreProtectedAndTenantBound()
    {
        var service = new ApiAccessTokenService(new EphemeralDataProtectionProvider(), TimeProvider.System);
        var user = new AuthenticatedUserDto { UserId = Guid.NewGuid(), TenantId = Guid.NewGuid(), UserName = "verified-user" };
        var sessionId = Guid.NewGuid();
        var token = service.Issue(user, sessionId, out var expires);
        var identity = service.Read(token);
        Assert.Equal(user.UserId, identity.UserId);
        Assert.Equal(user.TenantId, identity.TenantId);
        Assert.Equal(sessionId, identity.SessionId);
        Assert.InRange(expires - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(29), TimeSpan.FromMinutes(31));
        Assert.Throws<CryptographicException>(() => service.Read(token[..^4] + "xxxx"));
        var other = new ApiAccessTokenService(new EphemeralDataProtectionProvider(), TimeProvider.System);
        Assert.Throws<CryptographicException>(() => other.Read(token));
    }

    [Fact]
    public void DevelopmentIdentity_DoesNotGrantPermissions()
    {
        var tenant = Guid.NewGuid();
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", tenant.ToString())], "Development"));
        Assert.False(AuthenticatedRequestContext.CanManagePolicy(user, tenant));
        Assert.DoesNotContain("NAV_ALL", AuthenticatedRequestContext.GetGrantedPermissions(user));
    }

    [Theory]
    [InlineData(typeof(TenantsController))]
    [InlineData(typeof(TenantFeaturesController))]
    [InlineData(typeof(HealthChecksController))]
    [InlineData(typeof(PlansController))]
    [InlineData(typeof(SubscriptionsController))]
    [InlineData(typeof(DeploymentBindingsController))]
    [InlineData(typeof(DeploymentStampsController))]
    [InlineData(typeof(RegionsController))]
    [InlineData(typeof(TenantDomainsController))]
    [InlineData(typeof(TenantQuotasController))]
    [InlineData(typeof(QuotaRulesController))]
    [InlineData(typeof(QuotaViolationsController))]
    [InlineData(typeof(FeatureCatalogController))]
    [InlineData(typeof(BackgroundJobsController))]
    [InlineData(typeof(PlatformEventsController))]
    [InlineData(typeof(UsageController))]
    [InlineData(typeof(SlaDefinitionsController))]
    [InlineData(typeof(SystemLogsController))]
    public void PlatformAdministration_RequiresExplicitRolePolicy(Type controller)
        => Assert.Equal("PlatformAdmin", Assert.Single(controller.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()).Policy);

    [Fact]
    public void Registration_IsNotAnonymous()
    {
        var method = typeof(AuthController).GetMethod(nameof(AuthController.Register))!;
        Assert.NotEmpty(method.GetCustomAttributes(typeof(AuthorizeAttribute), true));
        Assert.Empty(method.GetCustomAttributes(typeof(AllowAnonymousAttribute), true));
    }

    [Fact]
    public void SessionAdministration_RequiresAdministratorRole()
    {
        var authorization = Assert.Single(typeof(UserSessionsController).GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>());
        Assert.Equal("SYSTEM_ADMIN,TENANT_ADMIN", authorization.Roles);
    }

    [Fact]
    public async Task SessionAdministration_RejectsDifferentTenant()
    {
        var tenantId = Guid.NewGuid();
        var controller = new UserSessionsController(null!)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", tenantId.ToString()), new Claim(ClaimTypes.Role, "TENANT_ADMIN")], "Test"))
                }
            }
        };
        var otherTenant = Guid.NewGuid();
        Assert.IsType<ForbidResult>(await controller.Search(otherTenant, null, null));
        Assert.IsType<ForbidResult>(await controller.RevokeAll(otherTenant, null, null, default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TenantBoundary_RejectsForgedTenantForRegularAndTenantAdmin(bool administrator)
    {
        var tenant = Guid.NewGuid();
        var claims = new List<Claim> { new("tenant_id", tenant.ToString()) };
        if (administrator) claims.Add(new(ClaimTypes.Role, "TENANT_ADMIN"));
        var http = new DefaultHttpContext { User = new(new ClaimsIdentity(claims, "Test")) };
        var context = new ActionExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), [], new Dictionary<string, object?> { ["tenantId"] = Guid.NewGuid() }, new object());
        var called = false;
        await new TenantBoundaryActionFilter().OnActionExecutionAsync(context, () => { called = true; return Task.FromResult(new ActionExecutedContext(context, [], context.Controller)); });
        Assert.False(called);
        Assert.IsType<ForbidResult>(context.Result);
    }

    [Fact]
    public async Task TenantBoundary_RejectsForgedBodyTenant()
    {
        var http = new DefaultHttpContext { User = new(new ClaimsIdentity([new Claim("tenant_id", Guid.NewGuid().ToString())], "Test")) };
        var context = new ActionExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), [], new Dictionary<string, object?> { ["request"] = new RegisterLoginUserRequest { TenantId = Guid.NewGuid() } }, new object());
        await new TenantBoundaryActionFilter().OnActionExecutionAsync(context, () => throw new InvalidOperationException("Should not execute"));
        Assert.IsType<ForbidResult>(context.Result);
    }

    [Theory]
    [InlineData("matching", true)]
    [InlineData("empty", false)]
    [InlineData("foreign", false)]
    public async Task PoloxiRequest_RequiresMatchingAuthenticatedTenant(string tenantKind, bool allowed)
    {
        var tenant = Guid.NewGuid();
        var supplied = tenantKind == "matching" ? tenant : tenantKind == "empty" ? Guid.Empty : Guid.NewGuid();
        var http = new DefaultHttpContext { User = new(new ClaimsIdentity([new Claim("tenant_id", tenant.ToString()), new Claim(ClaimTypes.Role, "TENANT_ADMIN")], "Test")) };
        var request = new Ams.Application.Features.Intelligence.PoloxiSearchRequest(supplied, Guid.NewGuid(), "list users", 50, "test");
        var context = new ActionExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), [], new Dictionary<string, object?> { ["request"] = request }, new object());
        var called = false;
        await new TenantBoundaryActionFilter().OnActionExecutionAsync(context, () => { called = true; return Task.FromResult(new ActionExecutedContext(context, [], context.Controller)); });
        Assert.Equal(allowed, called);
        if (allowed) Assert.Null(context.Result);
        else Assert.IsType<ForbidResult>(context.Result);
    }

    [Fact]
    public async Task Accounts_RejectForeignRecordIdsBeforeReadOrDelete()
    {
        var service = System.Reflection.DispatchProxy.Create<Ams.Application.Abstractions.Services.IAccountService, AccountServiceProxy>();
        var proxy = (AccountServiceProxy)(object)service;
        proxy.Account = new AccountDto { AccountId = Guid.NewGuid(), TenantId = Guid.NewGuid() };
        var tenant = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var controller = new AccountsController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new(new ClaimsIdentity([new("tenant_id", tenant.ToString()), new(ClaimTypes.NameIdentifier, userId.ToString()), new("permission", "ACCOUNT_MANAGE")], "Test")) } }
        };
        Assert.IsType<NotFoundResult>(await controller.GetById(proxy.Account.AccountId, CancellationToken.None));
        Assert.IsType<NotFoundResult>(await controller.GetContacts(proxy.Account.AccountId, CancellationToken.None));
        Assert.IsType<NotFoundResult>(await controller.Delete(proxy.Account.AccountId, Guid.NewGuid(), CancellationToken.None));
        Assert.Null(proxy.DeletedBy);
        proxy.Account.TenantId = tenant;
        Assert.IsType<NoContentResult>(await controller.Delete(proxy.Account.AccountId, Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(userId, proxy.DeletedBy);
    }

    public class AccountServiceProxy : System.Reflection.DispatchProxy
    {
        public AccountDto Account { get; set; } = new();
        public Guid? DeletedBy { get; set; }
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "GetByIdAsync") return Task.FromResult<AccountDto?>(Account);
            if (method?.Name == "DeleteAsync") { DeletedBy = (Guid?)args![1]; return Task.CompletedTask; }
            throw new InvalidOperationException("Unexpected service call: " + method?.Name);
        }
    }

    [Fact]
    public async Task LeadScoringHub_RejectsForeignTenantGroups()
    {
        var hub = new Ams.Api.Hubs.LeadScoringHub { Context = new TestHubContext() };
        var foreignTenant = Guid.NewGuid();
        await Assert.ThrowsAsync<Microsoft.AspNetCore.SignalR.HubException>(() => hub.JoinTenant(foreignTenant));
        await Assert.ThrowsAsync<Microsoft.AspNetCore.SignalR.HubException>(() => hub.LeaveTenant(foreignTenant));
    }

    private sealed class TestHubContext : Microsoft.AspNetCore.SignalR.HubCallerContext
    {
        public override string ConnectionId => "test";
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal User { get; } = new(new ClaimsIdentity([new("tenant_id", Guid.NewGuid().ToString())], "Test"));
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override Microsoft.AspNetCore.Http.Features.IFeatureCollection Features { get; } = new Microsoft.AspNetCore.Http.Features.FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }
    }
}
