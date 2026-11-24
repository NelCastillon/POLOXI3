using Legal.Application.Features.Intelligence.Decision;

namespace Legal.Application.Abstractions.Persistence;

public interface IEvidenceWorkspaceRepository
{
    Task<EvidenceWorkspaceDto> GetAsync(Guid tenantId, Guid actorUserId, Guid matterId, bool canReadRestricted, CancellationToken token = default);
    Task<EvidenceSearchResult> SearchAsync(Guid tenantId, Guid actorUserId, Guid matterId, EvidenceSearchRequest request, bool canReadRestricted, CancellationToken token = default);
    Task<IReadOnlySet<Guid>> GetReadableDocumentIdsAsync(Guid tenantId, Guid actorUserId, Guid matterId, bool canReadRestricted, CancellationToken token = default);
    Task<bool> CanReadVersionAsync(Guid tenantId, Guid actorUserId, Guid versionId, bool canReadRestricted, CancellationToken token = default);
    Task SaveDocumentAsync(Guid tenantId, Guid actorUserId, Guid matterId, Guid documentId, EvidenceDocumentReviewRequest request, bool canReadRestricted, CancellationToken token = default);
    Task<Guid> SavePassageAsync(Guid tenantId, Guid actorUserId, Guid matterId, EvidencePassageReviewRequest request, bool canReadRestricted, CancellationToken token = default);
    Task<Guid> SaveEventAsync(Guid tenantId, Guid actorUserId, Guid matterId, EvidenceChronologyRequest request, bool canReadRestricted, CancellationToken token = default);
    Task<Guid> SaveTaskAsync(Guid tenantId, Guid actorUserId, Guid matterId, EvidenceTaskRequest request, bool canReadRestricted, CancellationToken token = default);
    Task<Guid> SaveViewAsync(Guid tenantId, Guid actorUserId, Guid matterId, EvidenceSavedViewRequest request, CancellationToken token = default);
    Task<Guid> CreatePacketAsync(Guid tenantId, Guid actorUserId, Guid matterId, EvidencePacketRequest request, CancellationToken token = default);
    Task<Guid> AddPacketItemAsync(Guid tenantId, Guid actorUserId, Guid matterId, Guid packetId, EvidencePacketItemRequest request, bool canReadRestricted, CancellationToken token = default);
    Task RemovePacketItemAsync(Guid tenantId, Guid actorUserId, Guid matterId, Guid packetId, Guid itemId, CancellationToken token = default);
    Task<string> PreviewPacketAsync(Guid tenantId, Guid actorUserId, Guid matterId, Guid packetId, bool canReadRestricted, CancellationToken token = default);
    Task<string> ExportPacketAsync(Guid tenantId, Guid actorUserId, Guid matterId, Guid packetId, bool canReadRestricted, CancellationToken token = default);
}
