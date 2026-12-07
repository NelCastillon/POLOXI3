using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Ams.Api.Filters;

public sealed class TenantBoundaryActionFilter : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null) { await next(); return; }
        var user = context.HttpContext.User;
        var tenant = AuthenticatedRequestContext.GetTenantId(user);
        if (user.Identity?.IsAuthenticated != true || tenant is null || tenant == Guid.Empty)
        { context.Result = new UnauthorizedResult(); return; }
        var platform = context.HttpContext.GetEndpoint()?.Metadata.GetOrderedMetadata<IAuthorizeData>()
            .Any(a => a.Policy == "PlatformAdmin") == true && user.IsInRole("SYSTEM_ADMIN");
        if (!platform)
        {
            foreach (var pair in context.ActionArguments)
            {
                if (string.Equals(pair.Key, "tenantId", StringComparison.OrdinalIgnoreCase) && pair.Value is Guid supplied && supplied != tenant)
                { context.Result = new ForbidResult(); return; }
                if (pair.Value is null) continue;
                var property = pair.Value.GetType().GetProperty("TenantId");
                if ((property?.PropertyType == typeof(Guid) || property?.PropertyType == typeof(Guid?)) && property.GetValue(pair.Value) is Guid bodyTenant && bodyTenant != tenant)
                { context.Result = new ForbidResult(); return; }
            }
        }
        await next();
    }
}
