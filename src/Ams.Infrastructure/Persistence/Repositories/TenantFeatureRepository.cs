using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.TenantFeatures;
using Dapper;
using System.ComponentModel.DataAnnotations;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class TenantFeatureRepository : ITenantFeatureRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;

    public TenantFeatureRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    public async Task<IReadOnlyList<TenantFeatureDto>> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        // Returns all catalog features, LEFT JOINed with tenant overrides so every
        // feature appears in the grid — tenant overrides override the plan default.
        const string sql = @"
SELECT
    ISNULL(tf.TenantFeatureId, f.FeatureId) AS TenantFeatureId,
    @TenantId                               AS TenantId,
    f.FeatureCode,
    f.FeatureName,
    ISNULL(tf.IsEnabled, f.IsEnabled) AS IsEnabled,
    tf.EffectiveStartDate AS EffectiveStartUtc,
    tf.EffectiveEndDate AS EffectiveEndUtc,
    CASE WHEN tf.TenantFeatureId IS NULL THEN 'CatalogDefault' ELSE 'TenantOverride' END AS SourceType,
    tf.CreatedDateUtc AS EnabledDateUtc,
    tf.ModifiedDateUtc
FROM Core.Feature f
LEFT JOIN Core.TenantFeature tf
    ON tf.FeatureCode = f.FeatureCode
    AND tf.TenantId   = @TenantId
    AND tf.IsDeleted = 0
WHERE f.IsEnabled = 1
ORDER BY f.FeatureCode;";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = await cn.QueryAsync<TenantFeatureDto>(
            new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: cancellationToken));
        return rows.AsList();
    }

    public async Task UpsertOverrideAsync(Guid tenantId, OverrideTenantFeatureRequest request, CancellationToken cancellationToken = default)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        const string sql = @"
MERGE Core.TenantFeature AS target
USING (SELECT @TenantId AS TenantId, @FeatureCode AS FeatureCode) AS src
    ON target.TenantId = src.TenantId AND target.FeatureCode = src.FeatureCode
WHEN MATCHED THEN
    UPDATE SET
        IsEnabled         = @IsEnabled,
        EffectiveStartDate = @EffectiveStartUtc,
        EffectiveEndDate   = @EffectiveEndUtc,
        IsDeleted = 0,
        ModifiedDateUtc   = SYSUTCDATETIME()
WHEN NOT MATCHED THEN
    INSERT (TenantFeatureId, TenantId, FeatureCode, IsEnabled, EffectiveStartDate, EffectiveEndDate, CreatedDateUtc)
    VALUES (NEWID(), @TenantId, @FeatureCode, @IsEnabled, @EffectiveStartUtc, @EffectiveEndUtc, SYSUTCDATETIME());";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            TenantId          = tenantId,
            FeatureCode       = request.FeatureCode,
            IsEnabled         = request.IsEnabled,
            EffectiveStartUtc = request.EffectiveStartUtc,
            EffectiveEndUtc   = request.EffectiveEndUtc,
            SourceType        = request.SourceType
        }, cancellationToken: cancellationToken));
    }

    public async Task SetEnabledAsync(Guid tenantId, string featureCode, bool enabled, CancellationToken cancellationToken = default)
    {
        const string sql = @"
MERGE Core.TenantFeature AS target
USING (SELECT @TenantId AS TenantId, @FeatureCode AS FeatureCode) AS src
    ON target.TenantId = src.TenantId AND target.FeatureCode = src.FeatureCode
WHEN MATCHED THEN
    UPDATE SET IsEnabled = @Enabled, IsDeleted = 0, ModifiedDateUtc = SYSUTCDATETIME()
WHEN NOT MATCHED THEN
    INSERT (TenantFeatureId, TenantId, FeatureCode, IsEnabled, CreatedDateUtc)
    VALUES (NEWID(), @TenantId, @FeatureCode, @Enabled, SYSUTCDATETIME());";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql,
            new { TenantId = tenantId, FeatureCode = featureCode, Enabled = enabled },
            cancellationToken: cancellationToken));
    }

    public async Task ResetToDefaultAsync(Guid tenantId, string featureCode, CancellationToken cancellationToken = default)
    {
        const string sql = "UPDATE Core.TenantFeature SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME() WHERE TenantId = @TenantId AND FeatureCode = @FeatureCode AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql,
            new { TenantId = tenantId, FeatureCode = featureCode },
            cancellationToken: cancellationToken));
    }
}
