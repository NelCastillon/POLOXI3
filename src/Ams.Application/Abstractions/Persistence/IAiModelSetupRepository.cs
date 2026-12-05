using Ams.Application.Features.AiConfig;
namespace Ams.Application.Abstractions.Persistence;

public interface IAiModelSetupRepository
{
    Task<ModelSetupData> GetAsync(Guid tenantId, CancellationToken ct);
    Task<IReadOnlyList<Ams.Application.Features.ChatIntake.ChatIntakeModelOption>> GetChatModelsAsync(Guid tenantId, CancellationToken ct);
    Task SaveModelAsync(Guid tenantId, Guid userId, Guid? id, ModelSetupModelRequest request, CancellationToken ct);
    Task SaveModuleAsync(Guid tenantId, Guid userId, Guid? id, ModuleModelSetupRequest request, CancellationToken ct);
    Task DeleteAsync(Guid tenantId, Guid userId, Guid id, bool model, byte[] rowVersion, CancellationToken ct);
}
