using Ams.Application.Common.Dtos;
using Ams.Application.Features.Documents;

namespace Ams.Application.Abstractions.Persistence;

public interface IDocumentExceptionRepository
{
    Task<IReadOnlyList<DocumentExceptionDto>> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default);
    Task<DocumentExceptionDto?> GetByIdAsync(Guid tenantId, Guid documentExceptionId, CancellationToken cancellationToken = default);
    Task<Guid> CreateAsync(CreateDocumentExceptionRequest request, CancellationToken cancellationToken = default);
    Task<bool> ClassifyAsync(Guid tenantId, ClassifyDocumentExceptionRequest request, CancellationToken cancellationToken = default);
    Task<bool> UpdateStatusAsync(Guid tenantId, UpdateDocumentExceptionStatusRequest request, CancellationToken cancellationToken = default);
}
