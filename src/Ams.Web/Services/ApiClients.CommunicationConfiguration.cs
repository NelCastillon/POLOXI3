using System.Net.Http.Json;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.CommunicationConfig;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    public async Task<CommunicationChoice[]> RelatedAsync(Guid threadId)
        => await _httpClient.GetFromJsonAsync<CommunicationChoice[]>($"api/communications/directory/threads/{threadId}") ?? [];

    public async Task QueueConversationEmailAsync(Guid messageId)
    {
        using var response = await _httpClient.PostAsync($"api/communications/messages/{messageId}/email", null);
        if (response.StatusCode == System.Net.HttpStatusCode.Conflict) throw new InvalidOperationException(await response.Content.ReadAsStringAsync());
        response.EnsureSuccessStatusCode();
    }

    public async Task<CommunicationDirectory> LoadCommunicationDirectoryAsync(bool conversations = false)
        => await _httpClient.GetFromJsonAsync<CommunicationDirectory>($"api/communications/directory?conversations={conversations}")
            ?? throw new InvalidOperationException("Communication settings unavailable.");

    public Task<PagedResult<NotificationDto>> LoadNotificationRegisterAsync(Guid tenantId, string? search)
        => LoadRegisterPagesAsync<NotificationDto>(page => SearchNotificationsAsync(tenantId, search, page, 100), n => n.NotificationId);

    public Task<PagedResult<CommunicationConfigItemDto>?> SearchCommunicationConfigItemsAsync(Guid tenantId, string kind, string? searchTerm = null, int pageNumber = 1, int pageSize = 50, CancellationToken ct = default)
        => _httpClient.GetFromJsonAsync<PagedResult<CommunicationConfigItemDto>>($"api/communication-config?tenantId={tenantId}&kind={Uri.EscapeDataString(kind)}&searchTerm={Uri.EscapeDataString(searchTerm ?? string.Empty)}&pageNumber={pageNumber}&pageSize={pageSize}", ct);

    public async Task<Guid> CreateCommunicationConfigItemAsync(CreateCommunicationConfigItemRequest request, CancellationToken ct = default)
    {
        var r = await _httpClient.PostAsJsonAsync("api/communication-config", request, ct);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<IdResult>(cancellationToken: ct))!.Id;
    }

    public async Task UpdateCommunicationConfigItemAsync(Guid id, UpdateCommunicationConfigItemRequest request, CancellationToken ct = default)
        => (await _httpClient.PutAsJsonAsync($"api/communication-config/{id}", request, ct)).EnsureSuccessStatusCode();

    public async Task DeleteCommunicationConfigItemAsync(Guid id, CancellationToken ct = default)
        => (await _httpClient.DeleteAsync($"api/communication-config/{id}", ct)).EnsureSuccessStatusCode();
}
