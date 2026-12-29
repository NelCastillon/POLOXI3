using Ams.Application.Common.Dtos;

namespace Ams.Application.Abstractions.Persistence;

public interface ICommissionFinanceRepository
{
    Task<Guid?> GetResourceTenantAsync(string resourceKind, Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CommissionFinanceOptionDto>> GetOptionsAsync(Guid tenantId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CommissionFinanceLinkDto>> GetLedgerLinksAsync(Guid tenantId, Guid ledgerId, CancellationToken cancellationToken = default);
}
