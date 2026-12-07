namespace Ams.Web.Services;

/// <summary>
/// Forwards the protected API credential from the signed-in user's cookie.
/// </summary>
public sealed class ActingUserHeaderHandler : DelegatingHandler
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public ActingUserHeaderHandler(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var user = _httpContextAccessor.HttpContext?.User;
        if (user?.Identity?.IsAuthenticated == true)
        {
            var token=user.FindFirst("ams_api_access_token")?.Value;
            if(!string.IsNullOrWhiteSpace(token)) request.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",token);
        }

        return base.SendAsync(request, cancellationToken);
    }

}
