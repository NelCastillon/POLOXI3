using Microsoft.AspNetCore.SignalR;

namespace Ams.Api.Hubs;

[Microsoft.AspNetCore.Authorization.Authorize]
public sealed class LeadScoringHub : Hub
{
    public Task JoinTenant(Guid tenantId)
        => Ams.Api.Security.AuthenticatedRequestContext.HasTenantAccess(Context.User!, tenantId)
            ? Groups.AddToGroupAsync(Context.ConnectionId, TenantGroup(tenantId))
            : throw new HubException("Organization access denied.");

    public Task LeaveTenant(Guid tenantId)
        => Ams.Api.Security.AuthenticatedRequestContext.HasTenantAccess(Context.User!, tenantId)
            ? Groups.RemoveFromGroupAsync(Context.ConnectionId, TenantGroup(tenantId))
            : throw new HubException("Organization access denied.");

    public static string TenantGroup(Guid tenantId) => $"tenant:{tenantId:N}";
}
