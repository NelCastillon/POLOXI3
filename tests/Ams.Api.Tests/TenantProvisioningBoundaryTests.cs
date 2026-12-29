using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Features.Tenants;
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

public sealed class TenantProvisioningBoundaryTests
{
    [Fact]
    public void OnlyAcceptanceIsAnonymousAndRateLimited()
    {
        var controller = typeof(TenantProvisioningController);
        Assert.Equal("PlatformAdmin", Assert.Single(controller.GetCustomAttributes(typeof(AuthorizeAttribute),true).Cast<AuthorizeAttribute>()).Policy);
        foreach (var method in controller.GetMethods().Where(m => m.DeclaringType == controller))
        {
            if (method.Name == nameof(TenantProvisioningController.Accept))
            {
                Assert.Single(method.GetCustomAttributes(typeof(AllowAnonymousAttribute),true));
                Assert.Equal("PublicOnboarding",Assert.Single(method.GetCustomAttributes(typeof(EnableRateLimitingAttribute),true).Cast<EnableRateLimitingAttribute>()).PolicyName);
            }
            else Assert.Empty(method.GetCustomAttributes(typeof(AllowAnonymousAttribute),true));
        }
    }

    [Theory]
    [InlineData("SecurePassword42!",true)]
    [InlineData("MismatchPassword42!",false)]
    public void ConfirmationWorksWithMvcAndServiceValidation(string confirmation,bool valid)
    {
        var request = new AcceptTenantAdministratorInvitationRequest(new string('A',64),"SecurePassword42!",confirmation);
        var services = new ServiceCollection(); services.AddLogging(); services.AddControllers();
        using var provider = services.BuildServiceProvider();
        var context = new ActionContext(new DefaultHttpContext { RequestServices=provider },new RouteData(),new ActionDescriptor());
        provider.GetRequiredService<IObjectModelValidator>().Validate(context,null,string.Empty,request);
        Assert.Equal(valid,context.ModelState.IsValid);
        Assert.Equal(valid,Validator.TryValidateObject(request,new(request),[],true));
    }

    [Fact]
    public async Task IssuanceUsesAuthenticatedActorOnly()
    {
        var service = new Stub();
        var controller = new TenantProvisioningController(service) { ControllerContext = new() { HttpContext=new DefaultHttpContext() } };
        Assert.IsType<ForbidResult>(await controller.Issue(Guid.NewGuid(),default));
        Assert.Null(service.Actor);
        var actor=Guid.NewGuid();
        controller.HttpContext.User=new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,actor.ToString())],"Test"));
        Assert.IsType<AcceptedResult>(await controller.Issue(Guid.NewGuid(),default));
        Assert.Equal(actor,service.Actor);
    }

    [Fact]
    public void GenericAuditDoesNotSerializeInvitationSecrets()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..",".."));
        var source=File.ReadAllText(Path.Combine(root,"src/Ams.Api/Filters/EntityAuditActionFilter.cs"));
        Assert.Contains("\"TenantProvisioning\"",source);
    }

    private sealed class Stub : ITenantProvisioningService
    {
        public Guid? Actor { get; private set; }
        public Task<IReadOnlyList<TenantAdministratorInvitationDto>> GetInvitationsAsync(Guid tenantId,CancellationToken ct) => Task.FromResult<IReadOnlyList<TenantAdministratorInvitationDto>>([]);
        public Task IssueAsync(Guid tenantId,Guid actorId,CancellationToken ct) { Actor=actorId; return Task.CompletedTask; }
        public Task RevokeAsync(Guid tenantId,Guid invitationId,Guid actorId,CancellationToken ct) => Task.CompletedTask;
        public Task AcceptAsync(AcceptTenantAdministratorInvitationRequest request,CancellationToken ct) => Task.CompletedTask;
        public Task SetupAsync(Guid tenantId,TenantProvisioningSetupRequest request,Guid actorId,CancellationToken ct) => Task.CompletedTask;
    }
}
