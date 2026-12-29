using System.Net.Http.Json;
using Ams.Application.Features.Iam;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    public async Task<IReadOnlyList<string>> GetManagedUserTypesAsync(Guid tenantId)
        => await _httpClient.GetFromJsonAsync<List<string>>($"api/user-management/{tenantId}/user-types") ?? [];
    public async Task<IReadOnlyList<UserTeamOption>> GetManagedTeamsAsync(Guid tenantId)
        => await _httpClient.GetFromJsonAsync<List<UserTeamOption>>($"api/user-management/{tenantId}/teams") ?? [];
    public async Task<IReadOnlyList<UserMembership>> GetManagedUserTeamsAsync(Guid tenantId, Guid userId)
        => await _httpClient.GetFromJsonAsync<List<UserMembership>>($"api/user-management/{tenantId}/users/{userId}/teams") ?? [];
    public async Task<IReadOnlyList<UserInvitationDto>> GetManagedUserInvitationsAsync(Guid tenantId)
        => await _httpClient.GetFromJsonAsync<List<UserInvitationDto>>($"api/user-management/{tenantId}/invitations") ?? [];
    public async Task AssignManagedUserTeamAsync(Guid tenantId, Guid userId, Guid teamId)
    {
        var response = await _httpClient.PostAsJsonAsync($"api/user-management/{tenantId}/users/{userId}/teams", new AssignManagedUserTeamRequest(teamId));
        response.EnsureSuccessStatusCode();
    }
    public async Task InviteManagedUserAsync(Guid tenantId, InviteManagedUserRequest request)
    {
        var response = await _httpClient.PostAsJsonAsync($"api/user-management/{tenantId}/invitations", request);
        response.EnsureSuccessStatusCode();
    }
    public async Task AcceptManagedUserInvitationAsync(AcceptManagedUserInvitationRequest request)
    {
        var response = await _httpClient.PostAsJsonAsync("api/user-management/invitations/accept", request);
        response.EnsureSuccessStatusCode();
    }
    public async Task ResetManagedUserMfaAsync(Guid tenantId, Guid userId)
    {
        var response = await _httpClient.PostAsync($"api/user-management/{tenantId}/users/{userId}/mfa/reset", null);
        response.EnsureSuccessStatusCode();
    }
    public async Task RevokeManagedUserSessionsAsync(Guid tenantId, Guid userId)
    {
        var response = await _httpClient.PostAsync($"api/user-management/{tenantId}/users/{userId}/sessions/revoke", null);
        response.EnsureSuccessStatusCode();
    }
}
