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

public sealed class TenantOnboardingBoundaryTests
{
    [Theory]
    [InlineData("", false)]
    [InlineData("short", false)]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", true)]
    public void VerificationRequestSupportsMvcValidation(string token, bool valid)
        => Assert.Equal(valid, ValidateWithMvc(new VerifyTenantOnboardingRequest(token)));

    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("Approved for provisioning review", true)]
    public void ReviewRequestSupportsMvcAndServiceValidation(string notes, bool valid)
    {
        var request = new ReviewTenantOnboardingRequest(true, notes);
        Assert.Equal(valid, ValidateWithMvc(request));
        Assert.Equal(valid, System.ComponentModel.DataAnnotations.Validator.TryValidateObject(request, new(request), [], true));
    }

    [Fact]
    public void ReviewRequestRejectsNotesExceedingDatabaseLimit()
    {
        var request = new ReviewTenantOnboardingRequest(true, new string('A', 2001));
        Assert.False(ValidateWithMvc(request));
        Assert.False(System.ComponentModel.DataAnnotations.Validator.TryValidateObject(request, new(request), [], true));
    }

    private static bool ValidateWithMvc(object request)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControllers();
        using var provider = services.BuildServiceProvider();
        var context = new ActionContext(new DefaultHttpContext { RequestServices = provider }, new RouteData(), new ActionDescriptor());
        provider.GetRequiredService<IObjectModelValidator>().Validate(context, null, string.Empty, request);
        return context.ModelState.IsValid;
    }

    [Fact]
    public void OnlySubmissionAndVerificationAreAnonymousAndThrottled()
    {
        Assert.Equal("PlatformAdmin", Assert.Single(typeof(TenantOnboardingController).GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()).Policy);
        foreach (var name in new[] { nameof(TenantOnboardingController.Submit), nameof(TenantOnboardingController.Verify) })
        {
            var method = typeof(TenantOnboardingController).GetMethod(name)!;
            Assert.Single(method.GetCustomAttributes(typeof(AllowAnonymousAttribute), true));
            Assert.Equal("PublicOnboarding", Assert.Single(method.GetCustomAttributes(typeof(EnableRateLimitingAttribute), true).Cast<EnableRateLimitingAttribute>()).PolicyName);
        }
        foreach (var name in new[] { nameof(TenantOnboardingController.Requests), nameof(TenantOnboardingController.Review) })
            Assert.Empty(typeof(TenantOnboardingController).GetMethod(name)!.GetCustomAttributes(typeof(AllowAnonymousAttribute), true));
    }

    [Fact]
    public async Task ReviewRequiresClaimActorAndCannotAcceptCallerActor()
    {
        var service = new ServiceStub();
        var controller = new TenantOnboardingController(service) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        Assert.IsType<ForbidResult>(await controller.Review(Guid.NewGuid(), new(true, "Review"), CancellationToken.None));
        Assert.Null(service.Actor);
        var actor = Guid.NewGuid();
        controller.HttpContext.User = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.ToString()), new Claim(ClaimTypes.Role, "SYSTEM_ADMIN")], "Test"));
        Assert.IsType<OkObjectResult>(await controller.Review(Guid.NewGuid(), new(true, "Review"), CancellationToken.None));
        Assert.Equal(actor, service.Actor);
    }

    private sealed class ServiceStub : ITenantOnboardingService
    {
        public Guid? Actor { get; private set; }
        public Task SubmitAsync(SubmitTenantOnboardingRequest request, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<bool> VerifyAsync(string token, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<IReadOnlyList<TenantOnboardingRequestDto>> GetRequestsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TenantOnboardingRequestDto>>([]);
        public Task ReviewAsync(Guid requestId, ReviewTenantOnboardingRequest request, Guid actorId, CancellationToken cancellationToken) { Actor = actorId; return Task.CompletedTask; }
        public Task<Guid> CompleteRegistryAsync(Guid requestId, Guid actorId, CancellationToken cancellationToken) { Actor = actorId; return Task.FromResult(Guid.NewGuid()); }
    }
}
