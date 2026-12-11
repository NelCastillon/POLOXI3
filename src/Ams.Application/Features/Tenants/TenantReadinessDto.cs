namespace Ams.Application.Features.Tenants;

public sealed record TenantReadinessDto(Guid TenantId, IReadOnlyList<string> Blockers)
{
    public bool IsReady => Blockers.Count == 0;
}
