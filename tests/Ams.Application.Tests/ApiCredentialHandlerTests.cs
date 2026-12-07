using System.Net;
using System.Security.Claims;
using Ams.Web.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Ams.Application.Tests;

public sealed class ApiCredentialHandlerTests
{
    [Fact]
    public async Task CircuitScopes_ForwardOnlyTheirOwnTokensWithoutHttpContext()
    {
        foreach (var token in new[] { "tenant-a-token", "tenant-b-token" })
        {
            var capture = new CaptureHandler();
            using var client = new HttpClient(new ApiCredentialHandler(new StateProvider(token), new HttpContextAccessor()) { InnerHandler = capture });
            await client.GetAsync("https://ams.invalid/api/accounts");
            Assert.Equal("Bearer " + token, capture.Authorization);
        }
    }

    [Fact]
    public async Task AnonymousHttpLogin_DoesNotForwardSpoofedAuthorization()
    {
        var capture = new CaptureHandler();
        using var client = new HttpClient(new ApiCredentialHandler(new StateProvider(null), new HttpContextAccessor { HttpContext = new DefaultHttpContext() }) { InnerHandler = capture });
        client.DefaultRequestHeaders.Authorization = new("Bearer", "spoofed");
        await client.GetAsync("https://ams.invalid/api/auth/organization");
        Assert.Null(capture.Authorization);
    }

    private sealed class StateProvider(string? token) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync()
            => Task.FromResult(new AuthenticationState(token is null ? new ClaimsPrincipal(new ClaimsIdentity()) : new ClaimsPrincipal(new ClaimsIdentity([new Claim("ams_api_access_token", token)], "Test"))));
    }
    private sealed class CaptureHandler : HttpMessageHandler
    {
        public string? Authorization { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorization = request.Headers.Authorization?.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
