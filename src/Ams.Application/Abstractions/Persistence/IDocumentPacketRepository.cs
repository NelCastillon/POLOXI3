using Ams.Application.Common.Dtos;
using Ams.Application.Features.Documents;

namespace Ams.Application.Abstractions.Persistence;

public interface IDocumentPacketRepository
{
    Task<IReadOnlyList<DocumentPacketDto>> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default);
    Task<DocumentPacketDto?> GetByIdAsync(Guid tenantId, Guid documentPacketId, CancellationToken cancellationToken = default);
    Task<Guid> CreateAsync(CreateDocumentPacketRequest request, CancellationToken cancellationToken = default);
    Task<Guid?> AddDocumentAsync(Guid tenantId, AddDocumentPacketDocumentRequest request, CancellationToken cancellationToken = default);
    Task<bool> RemoveDocumentAsync(Guid tenantId, Guid packetDocumentId, Guid? modifiedByUserId, CancellationToken cancellationToken = default);
    Task<bool> ReorderDocumentsAsync(Guid tenantId, ReorderDocumentPacketDocumentsRequest request, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(Guid tenantId, Guid documentPacketId, Guid? modifiedByUserId, CancellationToken cancellationToken = default);
}
