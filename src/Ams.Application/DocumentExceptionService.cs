using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Documents;

namespace Ams.Application;

public sealed class DocumentExceptionService : IDocumentExceptionService
{
    private readonly IDocumentExceptionRepository _repository;

    public DocumentExceptionService(IDocumentExceptionRepository repository) => _repository = repository;

    public Task<IReadOnlyList<DocumentExceptionDto>> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
        => _repository.GetByTenantAsync(tenantId, cancellationToken);

    public Task<DocumentExceptionDto?> GetByIdAsync(Guid tenantId, Guid documentExceptionId, CancellationToken cancellationToken = default)
        => _repository.GetByIdAsync(tenantId, documentExceptionId, cancellationToken);

    public Task<Guid> CreateAsync(CreateDocumentExceptionRequest request, CancellationToken cancellationToken = default)
        => _repository.CreateAsync(request, cancellationToken);

    public Task<bool> ClassifyAsync(Guid tenantId, ClassifyDocumentExceptionRequest request, CancellationToken cancellationToken = default)
        => _repository.ClassifyAsync(tenantId, request, cancellationToken);

    public Task<bool> UpdateStatusAsync(Guid tenantId, UpdateDocumentExceptionStatusRequest request, CancellationToken cancellationToken = default)
        => _repository.UpdateStatusAsync(tenantId, request, cancellationToken);
}
