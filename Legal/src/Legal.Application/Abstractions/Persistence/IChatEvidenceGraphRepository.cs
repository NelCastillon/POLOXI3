using Legal.Application.Features.Intelligence.Decision;

namespace Legal.Application.Abstractions.Persistence;

public interface IChatEvidenceGraphRepository
{
    Task SaveAsync(Guid tenantId, Guid actorId, Guid conversationId, ChatEvidenceGraph graph, CancellationToken token = default);
}
