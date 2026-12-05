using Ams.Application.Features.ChatIntake;
namespace Ams.Application.Abstractions.Services;
public interface IChatIntakeService
{
    Task<IReadOnlyList<ChatIntakeOption>> GetOptionsAsync(Guid tenantId, CancellationToken ct = default);
    Task<IReadOnlyList<ChatIntakeModelOption>> GetModelsAsync(Guid tenantId, CancellationToken ct = default);
    Task<IReadOnlyList<ChatIntakeDraft>> ListAsync(Guid tenantId, Guid userId, CancellationToken ct = default);
    Task<ChatIntakeDraft?> GetAsync(Guid tenantId, Guid userId, Guid id, CancellationToken ct = default);
    Task<ChatIntakeDraft> StartAsync(Guid tenantId, Guid userId, ChatIntakeStartRequest request, CancellationToken ct = default);
    Task<ChatIntakeDraft> AnalyzeAsync(Guid tenantId, Guid userId, Guid id, ChatIntakeAnalyzeRequest request, CancellationToken ct = default);
    Task<ChatIntakeDraft> UpdateAsync(Guid tenantId, Guid userId, Guid id, ChatIntakeDecisions request, CancellationToken ct = default);
    Task<ChatIntakeCreated> CreateAsync(Guid tenantId, Guid userId, Guid id, ChatIntakeCreateRequest request, CancellationToken ct = default);
    Task DispatchWorkflowsAsync(CancellationToken ct = default);
}
