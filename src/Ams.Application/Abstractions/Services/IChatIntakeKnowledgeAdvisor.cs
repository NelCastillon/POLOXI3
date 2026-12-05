using Ams.Application.Features.ChatIntake;

namespace Ams.Application.Abstractions.Services;

public interface IChatIntakeKnowledgeAdvisor
{
    Task<IReadOnlyList<ChatIntakeKnowledgeAdvice>> GetAdviceAsync(Guid tenantId, ChatIntakeFacts facts, CancellationToken ct);
}
