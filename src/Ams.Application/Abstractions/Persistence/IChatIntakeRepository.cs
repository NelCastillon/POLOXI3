using Ams.Application.Features.ChatIntake;
namespace Ams.Application.Abstractions.Persistence;

public interface IChatIntakeRepository
{
    Task<IReadOnlyList<ChatIntakeOption>> GetOptionsAsync(Guid tenantId, CancellationToken ct);
    Task<IReadOnlyList<Ams.Application.Features.SubmissionIntake.IntakeCoverageDefinition>> GetCoverageCatalogAsync(Guid tenantId, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<Ams.Application.Features.SubmissionIntake.IntakeCoverageDefinition>>([]);
    Task<IReadOnlyList<ChatIntakeDraft>> ListAsync(Guid tenantId, Guid userId, CancellationToken ct);
    Task<ChatIntakeDraft?> GetAsync(Guid tenantId, Guid userId, Guid id, CancellationToken ct);
    Task<Guid> StartAsync(Guid tenantId, Guid userId, ChatIntakeStartRequest request, CancellationToken ct);
    Task<ChatIntakePrompt> GetPromptAsync(Guid tenantId, CancellationToken ct);
    Task<IReadOnlyList<ChatIntakeSchemaField>> GetSubmissionSchemaAsync(CancellationToken ct);
    Task SaveAsync(ChatIntakeDraft draft, int expectedVersion, string userMessage, string assistantMessage, CancellationToken ct);
    Task<ChatIntakeResolution> ResolveAsync(ChatIntakeDraft draft, ChatIntakeDecisions? decisions, CancellationToken ct);
    Task AcquireCreationLockAsync(Guid tenantId, CancellationToken ct);
    Task LinkDocumentsAsync(ChatIntakeDraft draft, Guid submissionId, CancellationToken ct);
    Task CompleteAsync(ChatIntakeDraft draft, ChatIntakeCreateRequest request, Guid submissionId, Guid opportunityId, CancellationToken ct);
    Task<IReadOnlyList<ChatWorkflowDispatch>> GetPendingWorkflowAsync(CancellationToken ct);
    Task<bool> IsWorkflowStartedAsync(ChatWorkflowDispatch dispatch, CancellationToken ct);
    Task MarkWorkflowStartedAsync(ChatWorkflowDispatch dispatch, CancellationToken ct);
    Task FailWorkflowAsync(ChatWorkflowDispatch dispatch, string error, CancellationToken ct);
}
