using System.Net.Http.Headers;
using Microsoft.AspNetCore.Components.Authorization;

namespace Ams.Web.Services;

public sealed class ApiCredentialHandler(AuthenticationStateProvider authentication, IHttpContextAccessor httpContext) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        System.Security.Claims.ClaimsPrincipal? user;
        try
        {
            user = (await authentication.GetAuthenticationStateAsync()).User;
        }
        catch (InvalidOperationException) when (httpContext.HttpContext is not null)
        {
            user = httpContext.HttpContext.User;
        }
        var token = user?.Identity?.IsAuthenticated == true ? user.FindFirst("ams_api_access_token")?.Value : null;
        request.Headers.Authorization = string.IsNullOrWhiteSpace(token) ? null : new AuthenticationHeaderValue("Bearer", token);
        return await base.SendAsync(request, cancellationToken);
    }
}
