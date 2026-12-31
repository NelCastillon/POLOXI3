using Ams.Application.Common.Dtos;
using Ams.Application.Features.Documents;

namespace Ams.Application.Abstractions.Services;

public interface IAcordFormService
{
    Task<IReadOnlyList<AcordFormDto>> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default);
    Task<AcordFormOptions> GetOptionsAsync(Guid tenantId, CancellationToken cancellationToken = default);
    Task<AcordFormDto?> GetByIdAsync(Guid tenantId, Guid acordFormId, CancellationToken cancellationToken = default);
    Task<Guid> CreateAsync(CreateAcordFormRequest request, CancellationToken cancellationToken = default);
    Task<bool> UpdateStatusAsync(Guid tenantId, UpdateAcordFormStatusRequest request, CancellationToken cancellationToken = default);
}
