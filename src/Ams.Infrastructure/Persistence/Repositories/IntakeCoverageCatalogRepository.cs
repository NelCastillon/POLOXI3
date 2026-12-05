using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.SubmissionIntake;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class IntakeCoverageCatalogRepository(ISqlConnectionFactory factory) : IIntakeCoverageCatalogRepository
{
    public async Task<IReadOnlyList<IntakeCoverageDefinition>> GetAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        using var c = await factory.CreateOpenConnectionAsync(cancellationToken);
        const string sql = @"
SELECT d.IntakeCoverageDefinitionId,l.LobId,l.LobName,
COALESCE(ct.CoverageCode,t.CoverageCode) CoverageCode,COALESCE(ct.CoverageName,t.CoverageName) CoverageName
FROM Submissions.IntakeCoverageDefinition d
LEFT JOIN Policy.CoverageType ct ON ct.CoverageTypeId=d.CoverageTypeId AND ct.TenantId=d.TenantId AND ct.IsActive=1 AND ct.IsDeleted=0
LEFT JOIN Policy.PolicyCoverageDetailTemplate t ON t.TemplateId=d.TemplateId AND t.TenantId=d.TenantId AND t.IsActive=1 AND t.IsDeleted=0
LEFT JOIN Agency.LineOfBusiness l ON l.LobId=d.LobId AND l.TenantId=d.TenantId AND l.IsActive=1 AND l.IsDeleted=0
WHERE d.TenantId=@tenantId AND d.IsActive=1 AND d.IsDeleted=0
AND (d.CoverageTypeId IS NULL OR ct.CoverageTypeId IS NOT NULL) AND (d.TemplateId IS NULL OR t.TemplateId IS NOT NULL)
ORDER BY CoverageName,d.IntakeCoverageDefinitionId;
SELECT d.IntakeCoverageDefinitionId,f.TemplateFieldId,f.FieldCode,f.FieldLabel,f.FieldValueTypeCode,f.UnitOfMeasureCode,f.IsRequired
FROM Submissions.IntakeCoverageDefinition d
JOIN Policy.PolicyCoverageDetailTemplate t ON t.TemplateId=d.TemplateId AND t.TenantId=d.TenantId AND t.IsActive=1 AND t.IsDeleted=0
JOIN Policy.PolicyCoverageDetailTemplateField f ON f.TemplateId=t.TemplateId AND f.TenantId=t.TenantId AND f.IsDeleted=0
WHERE d.TenantId=@tenantId AND d.IsActive=1 AND d.IsDeleted=0
ORDER BY f.SortOrder,f.FieldCode;";
        using var result = await c.QueryMultipleAsync(new CommandDefinition(sql, new { tenantId }, cancellationToken: cancellationToken));
        var definitions = (await result.ReadAsync<IntakeCoverageDefinition>()).AsList();
        var fields = (await result.ReadAsync<IntakeCoverageFieldDefinition>()).ToLookup(f => f.IntakeCoverageDefinitionId);
        foreach (var definition in definitions) definition.Fields = fields[definition.IntakeCoverageDefinitionId].ToList();
        return definitions;
    }
}
