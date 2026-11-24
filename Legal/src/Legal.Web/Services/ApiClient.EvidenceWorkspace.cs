using System.Net.Http.Json;
using Legal.Application.Features.Intelligence.Decision;

namespace Legal.Web.Services;

public sealed partial class ApiClient
{
    public async Task<HttpResponseMessage> GetMediaContentResponseAsync(Guid versionId, string? range, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/legal_media/versions/{versionId}/content");
        if (!string.IsNullOrWhiteSpace(range)) request.Headers.TryAddWithoutValidation("Range", range);
        return await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    }
    public async Task<EvidenceAnalysisResult> AnalyzeEvidenceWorkspaceAsync(Guid matterId, EvidenceAnalysisRequest request, CancellationToken token = default)
    {
        using var response = await _httpClient.PostAsJsonAsync($"api/legal_decision/matters/{matterId}/evidence-workspace/analysis", request, token);
        await EnsureSuccessWithDetailAsync(response, token);
        return await response.Content.ReadFromJsonAsync<EvidenceAnalysisResult>(cancellationToken: token) ?? throw new InvalidOperationException("The analysis response was empty.");
    }
    public Task<IReadOnlyList<Legal.Application.Features.Intelligence.Decision.Media.MediaTimelineEntry>> GetMediaTimelineAsync(Guid matterId, Guid versionId, CancellationToken token = default)
        => WorkspaceGetAsync<IReadOnlyList<Legal.Application.Features.Intelligence.Decision.Media.MediaTimelineEntry>>($"api/legal_media/matters/{matterId}/versions/{versionId}/timeline", token);
    public async Task ReviewMediaTimelineAsync(Guid matterId, Guid versionId, Guid linkId, Legal.Application.Features.Intelligence.Decision.Media.MediaTimelineReviewRequest request, CancellationToken token = default)
    {
        using var response = await _httpClient.PostAsJsonAsync($"api/legal_media/matters/{matterId}/versions/{versionId}/timeline/{linkId}/review", request, token);
        await EnsureSuccessWithDetailAsync(response, token);
    }
    public async Task<EvidenceSearchResult> SearchEvidenceWorkspaceAsync(Guid matterId, EvidenceSearchRequest request, CancellationToken token = default)
    {
        using var response = await _httpClient.PostAsJsonAsync($"api/legal_decision/matters/{matterId}/evidence-workspace/search", request, token);
        await EnsureSuccessWithDetailAsync(response, token);
        return await response.Content.ReadFromJsonAsync<EvidenceSearchResult>(cancellationToken: token) ?? throw new InvalidOperationException("The evidence search response was empty.");
    }
    public Task<EvidenceWorkspaceDto> GetEvidenceWorkspaceAsync(Guid matterId, CancellationToken token = default)
        => WorkspaceGetAsync<EvidenceWorkspaceDto>($"api/legal_decision/matters/{matterId}/evidence-workspace", token);
    public Task<IReadOnlyList<LegalDocumentPassageDto>> GetEvidenceWorkspacePassagesAsync(Guid matterId, Guid versionId, CancellationToken token = default)
        => WorkspaceGetAsync<IReadOnlyList<LegalDocumentPassageDto>>($"api/legal_decision/matters/{matterId}/evidence-workspace/versions/{versionId}/passages", token);
    public async Task SaveEvidenceDocumentReviewAsync(Guid matterId, Guid documentId, EvidenceDocumentReviewRequest request, CancellationToken token = default)
    {
        using var response = await _httpClient.PutAsJsonAsync($"api/legal_decision/matters/{matterId}/evidence-workspace/documents/{documentId}/review", request, token);
        await EnsureSuccessWithDetailAsync(response, token);
    }
    public Task<Guid> SaveEvidencePassageReviewAsync(Guid matterId, EvidencePassageReviewRequest request, CancellationToken token = default)
        => WorkspacePostAsync($"api/legal_decision/matters/{matterId}/evidence-workspace/passage-reviews", request, token);
    public Task<Guid> SaveEvidenceChronologyAsync(Guid matterId, EvidenceChronologyRequest request, CancellationToken token = default)
        => WorkspacePostAsync($"api/legal_decision/matters/{matterId}/evidence-workspace/chronology", request, token);
    public Task<Guid> SaveEvidenceTaskAsync(Guid matterId, EvidenceTaskRequest request, CancellationToken token = default)
        => WorkspacePostAsync($"api/legal_decision/matters/{matterId}/evidence-workspace/tasks", request, token);
    public Task<Guid> SaveEvidenceViewAsync(Guid matterId, EvidenceSavedViewRequest request, CancellationToken token = default)
        => WorkspacePostAsync($"api/legal_decision/matters/{matterId}/evidence-workspace/saved-views", request, token);
    public Task<Guid> CreateEvidencePacketAsync(Guid matterId, EvidencePacketRequest request, CancellationToken token = default)
        => WorkspacePostAsync($"api/legal_decision/matters/{matterId}/evidence-workspace/packets", request, token);
    public Task<Guid> AddEvidencePacketItemAsync(Guid matterId, Guid packetId, EvidencePacketItemRequest request, CancellationToken token = default)
        => WorkspacePostAsync($"api/legal_decision/matters/{matterId}/evidence-workspace/packets/{packetId}/items", request, token);
    public async Task RemoveEvidencePacketItemAsync(Guid matterId, Guid packetId, Guid itemId, CancellationToken token = default)
    {
        using var response = await _httpClient.DeleteAsync($"api/legal_decision/matters/{matterId}/evidence-workspace/packets/{packetId}/items/{itemId}", token);
        await EnsureSuccessWithDetailAsync(response, token);
    }
    public async Task<string> PreviewEvidencePacketAsync(Guid matterId, Guid packetId, CancellationToken token = default)
    {
        using var response = await _httpClient.GetAsync($"api/legal_decision/matters/{matterId}/evidence-workspace/packets/{packetId}/preview", token);
        await EnsureSuccessWithDetailAsync(response, token);
        return await response.Content.ReadAsStringAsync(token);
    }
    public async Task<byte[]> ExportEvidencePacketAsync(Guid matterId, Guid packetId, CancellationToken token = default)
    {
        using var response = await _httpClient.GetAsync($"api/legal_decision/matters/{matterId}/evidence-workspace/packets/{packetId}/export", token);
        await EnsureSuccessWithDetailAsync(response, token);
        return await response.Content.ReadAsByteArrayAsync(token);
    }
    private async Task<T> WorkspaceGetAsync<T>(string url, CancellationToken token)
    {
        using var response = await _httpClient.GetAsync(url, token);
        await EnsureSuccessWithDetailAsync(response, token);
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: token) ?? throw new InvalidOperationException("The evidence workspace response was empty.");
    }
    private async Task<Guid> WorkspacePostAsync<T>(string url, T request, CancellationToken token)
    {
        using var response = await _httpClient.PostAsJsonAsync(url, request, token);
        await EnsureSuccessWithDetailAsync(response, token);
        return await response.Content.ReadFromJsonAsync<Guid>(cancellationToken: token);
    }
}
