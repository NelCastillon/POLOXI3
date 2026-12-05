using System.Net.Http.Json;
using Ams.Application.Features.AiConfig;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    public Task<ModelSetupData?> GetModelSetupAsync(CancellationToken ct = default)
        => _httpClient.GetFromJsonAsync<ModelSetupData>("api/ai-model-setup", ct);
    public Task SaveSetupModelAsync(Guid? id, ModelSetupModelRequest request) => SendModelSetupAsync(id.HasValue ? HttpMethod.Put : HttpMethod.Post, "models" + (id.HasValue ? $"/{id}" : ""), request);
    public Task SaveSetupModuleAsync(Guid? id, ModuleModelSetupRequest request) => SendModelSetupAsync(id.HasValue ? HttpMethod.Put : HttpMethod.Post, "modules" + (id.HasValue ? $"/{id}" : ""), request);
    public Task DeleteModelSetupAsync(string kind, Guid id, byte[] rowVersion) => SendModelSetupAsync(HttpMethod.Delete, $"{kind}/{id}", new { RowVersion = rowVersion });
    private async Task SendModelSetupAsync<T>(HttpMethod method, string path, T data)
    {
        using var request = new HttpRequestMessage(method, $"api/ai-model-setup/{path}") { Content = JsonContent.Create(data) };
        using var response = await _httpClient.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"Model setup failed ({(int)response.StatusCode}): {body}");
        }
    }
}
