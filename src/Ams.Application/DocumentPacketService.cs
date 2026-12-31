using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Documents;

namespace Ams.Application;

public sealed class DocumentPacketService : IDocumentPacketService
{
    private readonly IDocumentPacketRepository _repository;

    public DocumentPacketService(IDocumentPacketRepository repository) => _repository = repository;

    public Task<IReadOnlyList<DocumentPacketDto>> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
        => _repository.GetByTenantAsync(tenantId, cancellationToken);

    public Task<DocumentPacketDto?> GetByIdAsync(Guid tenantId, Guid documentPacketId, CancellationToken cancellationToken = default)
        => _repository.GetByIdAsync(tenantId, documentPacketId, cancellationToken);

    public Task<Guid> CreateAsync(CreateDocumentPacketRequest request, CancellationToken cancellationToken = default)
        => _repository.CreateAsync(request, cancellationToken);

    public Task<Guid?> AddDocumentAsync(Guid tenantId, AddDocumentPacketDocumentRequest request, CancellationToken cancellationToken = default)
        => _repository.AddDocumentAsync(tenantId, request, cancellationToken);

    public Task<bool> RemoveDocumentAsync(Guid tenantId, Guid packetDocumentId, Guid? modifiedByUserId, CancellationToken cancellationToken = default)
        => _repository.RemoveDocumentAsync(tenantId, packetDocumentId, modifiedByUserId, cancellationToken);

    public Task<bool> ReorderDocumentsAsync(Guid tenantId, ReorderDocumentPacketDocumentsRequest request, CancellationToken cancellationToken = default)
        => _repository.ReorderDocumentsAsync(tenantId, request, cancellationToken);

    public Task<bool> DeleteAsync(Guid tenantId, Guid documentPacketId, Guid? modifiedByUserId, CancellationToken cancellationToken = default)
        => _repository.DeleteAsync(tenantId, documentPacketId, modifiedByUserId, cancellationToken);
}
