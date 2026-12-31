using Ams.Application.Common.Dtos;

namespace Ams.Application.Abstractions.Services;

public interface ICsrWorkbenchService
{
    Task<CsrWorkbenchDto> GetWorkbenchAsync(Guid tenantId, Guid userId, bool teamScope, bool canViewAllTeams, Guid? branchId, Guid? teamId, CancellationToken cancellationToken = default);
}
