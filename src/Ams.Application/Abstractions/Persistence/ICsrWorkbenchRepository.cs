using Ams.Application.Common.Dtos;

namespace Ams.Application.Abstractions.Persistence;

public interface ICsrWorkbenchRepository
{
    Task<CsrWorkbenchDto> GetWorkbenchAsync(Guid tenantId, Guid userId, bool teamScope, bool canViewAllTeams, Guid? branchId, Guid? teamId, CancellationToken cancellationToken = default);
}
