using System.Net.Http.Json;
using System.Text.Json;
using Ams.Application.Features.ChatIntake;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    public async Task<List<ChatIntakeOption>> GetChatIntakeOptionsAsync() => await _httpClient.GetFromJsonAsync<List<ChatIntakeOption>>("api/chat-intake/options") ?? [];
    public async Task<List<ChatIntakeModelOption>> GetChatIntakeModelsAsync() => await _httpClient.GetFromJsonAsync<List<ChatIntakeModelOption>>("api/chat-intake/models") ?? [];
    public async Task<List<ChatIntakeDraft>> GetChatIntakesAsync() => await _httpClient.GetFromJsonAsync<List<ChatIntakeDraft>>("api/chat-intake") ?? [];
    public async Task<ChatIntakeDraft> GetChatIntakeAsync(Guid id) => await _httpClient.GetFromJsonAsync<ChatIntakeDraft>($"api/chat-intake/{id}") ?? throw new InvalidOperationException("Chat intake was not found.");
    public Task<ChatIntakeDraft> StartChatIntakeAsync(ChatIntakeStartRequest request) => SendChatIntakeAsync<ChatIntakeDraft>(HttpMethod.Post, "api/chat-intake", request);
    public Task<ChatIntakeDraft> AnalyzeChatIntakeAsync(Guid id, ChatIntakeAnalyzeRequest request) => SendChatIntakeAsync<ChatIntakeDraft>(HttpMethod.Post, $"api/chat-intake/{id}/analyze", request);
    public Task<ChatIntakeDraft> UpdateChatIntakeAsync(Guid id, ChatIntakeDecisions request) => SendChatIntakeAsync<ChatIntakeDraft>(HttpMethod.Put, $"api/chat-intake/{id}/decisions", request);
    public Task<ChatIntakeCreated> CreateChatIntakeSubmissionAsync(Guid id, ChatIntakeCreateRequest request) => SendChatIntakeAsync<ChatIntakeCreated>(HttpMethod.Post, $"api/chat-intake/{id}/create", request);
    private async Task<T> SendChatIntakeAsync<T>(HttpMethod method, string uri, object value)
    {
        using var request = new HttpRequestMessage(method, uri) { Content = JsonContent.Create(value) };
        using var response = await _httpClient.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            var message = $"Chat intake request failed ({(int)response.StatusCode}).";
            try
            {
                using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                if (problem.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
                    message = detail.GetString() ?? message;
            }
            catch (JsonException ex) { message = $"{message} The server error response could not be read: {ex.Message}"; }
            throw new InvalidOperationException(message);
        }
        return await response.Content.ReadFromJsonAsync<T>() ?? throw new InvalidOperationException("Chat intake returned an empty response.");
    }
}
