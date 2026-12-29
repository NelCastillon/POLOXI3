using System.Reflection;
using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class PolicyLookupBoundaryTests
{
    [Theory]
    [InlineData("tenant_id")]
    [InlineData("tenantId")]
    [InlineData("TenantId")]
    public async Task PolicyLookup_UsesAuthenticatedTenantAndForwardsCancellation(string tenantClaim)
    {
        var tenantId = Guid.NewGuid();
        var policyId = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var (controller, proxy) = Create(new Claim(tenantClaim, tenantId.ToString()));
        proxy.Policy = new PolicyRegisterDto { PolicyId = policyId };
        var result = Assert.IsType<OkObjectResult>(await controller.GetPolicyById(policyId, cancellation.Token));
        Assert.Same(proxy.Policy, result.Value);
        Assert.Equal(tenantId, proxy.TenantId);
        Assert.Equal(policyId, proxy.PolicyId);
        Assert.Equal(cancellation.Token, proxy.CancellationToken);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    public async Task PolicyLookup_RejectsMissingOrInvalidTenantWithoutCallingService(string? tenant)
    {
        var (controller, proxy) = Create(tenant is null ? null : new Claim("tenant_id", tenant));
        Assert.IsType<ForbidResult>(await controller.GetPolicyById(Guid.NewGuid(), CancellationToken.None));
        Assert.False(proxy.Called);
    }

    [Fact]
    public async Task PolicyLookup_ReturnsNotFoundWhenScopedServiceCannotFindPolicy()
    {
        var (controller, proxy) = Create(new Claim("tenant_id", Guid.NewGuid().ToString()));
        Assert.IsType<NotFoundResult>(await controller.GetPolicyById(Guid.NewGuid(), CancellationToken.None));
        Assert.True(proxy.Called);
    }

    [Fact]
    public void PolicyLookup_RequiresAuthentication()
        => Assert.NotNull(typeof(SubmissionsController).GetMethod(nameof(SubmissionsController.GetPolicyById))!.GetCustomAttribute<AuthorizeAttribute>());

    private static (SubmissionsController Controller, PolicyProxy Proxy) Create(Claim? tenant)
    {
        var service = DispatchProxy.Create<ISubmissionService, PolicyProxy>();
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new(ClaimTypes.Role, "TENANT_ADMIN") };
        if (tenant is not null) claims.Add(tenant);
        var controller = new SubmissionsController(service, null!)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) } }
        };
        return (controller, (PolicyProxy)(object)service);
    }

    public class PolicyProxy : DispatchProxy
    {
        public PolicyRegisterDto? Policy { get; set; }
        public bool Called { get; private set; }
        public Guid TenantId { get; private set; }
        public Guid PolicyId { get; private set; }
        public CancellationToken CancellationToken { get; private set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(ISubmissionService.GetPolicyByIdAsync)) throw new NotSupportedException(targetMethod?.Name);
            Called = true;
            TenantId = (Guid)args![0]!;
            PolicyId = (Guid)args[1]!;
            CancellationToken = (CancellationToken)args[2]!;
            return Task.FromResult(Policy);
        }
    }
}
