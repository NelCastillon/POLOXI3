using System.ComponentModel.DataAnnotations;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.AiConfig;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class AiModelSetupRepository(ISqlConnectionFactory factory) : IAiModelSetupRepository
{
    public async Task<IReadOnlyList<Ams.Application.Features.ChatIntake.ChatIntakeModelOption>> GetChatModelsAsync(Guid tenantId, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        return (await c.QueryAsync<Ams.Application.Features.ChatIntake.ChatIntakeModelOption>(new CommandDefinition(@"
SELECT m.ModelDeploymentId,s.DisplayName,m.ModelCode,CONVERT(bit,CASE WHEN f.PrimaryModelDeploymentId=m.ModelDeploymentId THEN 1 ELSE 0 END) IsDefault
FROM AI.ModelSetupCatalog s JOIN AI.ModelDeployment m ON m.ModelDeploymentId=s.ModelDeploymentId
JOIN AI.Provider p ON p.ProviderId=m.ProviderId
JOIN AI.FeaturePolicy f ON f.TenantId=s.TenantId AND f.FeatureCode=N'CHAT.SUBMISSION.INTAKE' AND f.IsEnabled=1 AND f.IsDeleted=0
WHERE s.TenantId=@tenantId AND s.IsActive=1 AND s.IsDeleted=0 AND m.IsActive=1 AND m.IsDeleted=0 AND p.IsActive=1 AND p.IsDeleted=0
AND (m.TenantId=@tenantId OR m.TenantId IS NULL) AND (p.TenantId=@tenantId OR p.TenantId IS NULL)
AND p.ProviderTypeCode=N'AZURE_OPENAI' AND m.CapabilityCode=N'CHAT'
AND m.MaximumOutputTokens>=f.MaximumOutputTokens AND CAST(f.MaximumInputTokens AS bigint)+f.MaximumOutputTokens<=m.ContextWindowTokens
ORDER BY IsDefault DESC,s.DisplayName;", new { tenantId }, cancellationToken: ct))).AsList();
    }
    public async Task<ModelSetupData> GetAsync(Guid tenantId, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        var models = (await c.QueryAsync<ModelSetupModel>(new CommandDefinition(@"SELECT s.ModelSetupCatalogId,s.TenantId,s.ModelDeploymentId,s.DisplayName,s.Description,s.IsActive,m.ModelCode,m.DeploymentName,m.ContextWindowTokens,m.MaximumOutputTokens,s.CreatedDateUtc,s.CreatedByUserId,s.ModifiedDateUtc,s.ModifiedByUserId,s.IsDeleted,s.RowVersion FROM AI.ModelSetupCatalog s JOIN AI.ModelDeployment m ON m.ModelDeploymentId=s.ModelDeploymentId WHERE s.TenantId=@tenantId AND s.IsDeleted=0 ORDER BY s.DisplayName;", new { tenantId }, cancellationToken: ct))).AsList();
        var modules = (await c.QueryAsync<ModuleModelSetup>(new CommandDefinition(@"SELECT s.ModuleModelSetupId,s.TenantId,s.FeaturePolicyId,s.DefaultModelId,s.FallbackModelId,f.ModuleCode,f.FeatureCode,d.DisplayName DefaultModelName,b.DisplayName FallbackModelName,s.Temperature,s.MaximumOutputTokens,s.TimeoutSeconds,s.RequiresHumanReview,s.IsEnabled,s.Description,s.CreatedDateUtc,s.CreatedByUserId,s.ModifiedDateUtc,s.ModifiedByUserId,s.IsDeleted,s.RowVersion FROM AI.ModuleModelSetup s JOIN AI.FeaturePolicy f ON f.FeaturePolicyId=s.FeaturePolicyId AND f.TenantId=s.TenantId JOIN AI.ModelSetupCatalog d ON d.ModelSetupCatalogId=s.DefaultModelId LEFT JOIN AI.ModelSetupCatalog b ON b.ModelSetupCatalogId=s.FallbackModelId WHERE s.TenantId=@tenantId AND s.IsDeleted=0 ORDER BY f.ModuleCode,f.FeatureCode;", new { tenantId }, cancellationToken: ct))).AsList();
        var deployments = (await c.QueryAsync<ModelSetupDeployment>(new CommandDefinition(@"SELECT m.ModelDeploymentId,m.ModelCode,m.DeploymentName,m.ModelFamily,m.ContextWindowTokens,m.MaximumOutputTokens FROM AI.ModelDeployment m JOIN AI.Provider p ON p.ProviderId=m.ProviderId WHERE (m.TenantId=@tenantId OR m.TenantId IS NULL) AND (p.TenantId=@tenantId OR p.TenantId IS NULL) AND p.ProviderTypeCode=N'AZURE_OPENAI' AND m.CapabilityCode=N'CHAT' AND m.IsActive=1 AND m.IsDeleted=0 AND p.IsActive=1 AND p.IsDeleted=0 ORDER BY m.ModelCode;", new { tenantId }, cancellationToken: ct))).AsList();
        var features = (await c.QueryAsync<ModelSetupFeature>(new CommandDefinition("SELECT FeaturePolicyId,ModuleCode,FeatureCode,PrimaryModelDeploymentId,FallbackModelDeploymentId,Temperature,MaximumOutputTokens,TimeoutSeconds,RequiresHumanReview,IsEnabled FROM AI.FeaturePolicy WHERE TenantId=@tenantId AND IsDeleted=0 ORDER BY ModuleCode,FeatureCode;", new { tenantId }, cancellationToken: ct))).AsList();
        return new(models, modules, deployments, features);
    }
    public async Task SaveModelAsync(Guid tenantId, Guid userId, Guid? id, ModelSetupModelRequest request, CancellationToken ct)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        using var c = await factory.CreateOpenConnectionAsync(ct);
        using var tx = c.BeginTransaction();
        await c.ExecuteAsync(new CommandDefinition(@"
IF NOT EXISTS(SELECT 1 FROM AI.ModelDeployment m JOIN AI.Provider p ON p.ProviderId=m.ProviderId WHERE m.ModelDeploymentId=@ModelDeploymentId AND (m.TenantId=@tenantId OR m.TenantId IS NULL) AND (p.TenantId=@tenantId OR p.TenantId IS NULL) AND m.IsDeleted=0 AND m.IsActive=1 AND m.CapabilityCode=N'CHAT' AND p.ProviderTypeCode=N'AZURE_OPENAI' AND p.IsActive=1 AND p.IsDeleted=0) THROW 51000,'Select an available Azure OpenAI LLM deployment.',1;
IF @id IS NOT NULL AND EXISTS(SELECT 1 FROM AI.ModuleModelSetup WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND IsDeleted=0 AND (DefaultModelId=@id OR FallbackModelId=@id)) AND (@IsActive=0 OR NOT EXISTS(SELECT 1 FROM AI.ModelSetupCatalog WHERE ModelSetupCatalogId=@id AND TenantId=@tenantId AND ModelDeploymentId=@ModelDeploymentId)) THROW 51000,'An assigned model cannot be deactivated or changed to another deployment.',1;
IF EXISTS(SELECT 1 FROM AI.ModelSetupCatalog WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND ModelDeploymentId=@ModelDeploymentId AND IsDeleted=0 AND (@id IS NULL OR ModelSetupCatalogId<>@id)) THROW 51000,'This deployment is already in the model catalog.',1;
IF @id IS NULL INSERT AI.ModelSetupCatalog(TenantId,ModelDeploymentId,DisplayName,Description,IsActive,CreatedByUserId) VALUES(@tenantId,@ModelDeploymentId,@DisplayName,@Description,@IsActive,@userId);
ELSE BEGIN UPDATE AI.ModelSetupCatalog SET ModelDeploymentId=@ModelDeploymentId,DisplayName=@DisplayName,Description=@Description,IsActive=@IsActive,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@userId WHERE TenantId=@tenantId AND ModelSetupCatalogId=@id AND RowVersion=@RowVersion AND IsDeleted=0; IF @@ROWCOUNT<>1 THROW 51000,'Model changed or is no longer accessible. Refresh before saving.',1; END;", new { tenantId, userId, id, request.ModelDeploymentId, request.DisplayName, request.Description, request.IsActive, request.RowVersion }, tx, cancellationToken: ct));
        tx.Commit();
    }
    public async Task SaveModuleAsync(Guid tenantId, Guid userId, Guid? id, ModuleModelSetupRequest request, CancellationToken ct)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        using var c = await factory.CreateOpenConnectionAsync(ct);
        using var tx = c.BeginTransaction();
        await c.ExecuteAsync(new CommandDefinition(@"
DECLARE @primary uniqueidentifier,@fallback uniqueidentifier;
IF NOT EXISTS(SELECT 1 FROM AI.FeaturePolicy WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND FeaturePolicyId=@FeaturePolicyId AND IsDeleted=0) THROW 51000,'Select a tenant module feature.',1;
IF EXISTS(SELECT 1 FROM AI.ModelSetupCatalog s JOIN AI.ModelDeployment m ON m.ModelDeploymentId=s.ModelDeploymentId JOIN AI.Provider p ON p.ProviderId=m.ProviderId CROSS JOIN AI.FeaturePolicy f WHERE s.TenantId=@tenantId AND s.ModelSetupCatalogId IN(@DefaultModelId,@FallbackModelId) AND f.TenantId=@tenantId AND f.FeaturePolicyId=@FeaturePolicyId AND ((m.TenantId IS NOT NULL AND m.TenantId<>@tenantId) OR (p.TenantId IS NOT NULL AND p.TenantId<>@tenantId) OR CAST(f.MaximumInputTokens AS bigint)+@MaximumOutputTokens>m.ContextWindowTokens)) THROW 51000,'Model tenant scope or input plus output capacity is incompatible with this feature.',1;
SELECT @primary=m.ModelDeploymentId FROM AI.ModelSetupCatalog s WITH(UPDLOCK,HOLDLOCK) JOIN AI.ModelDeployment m ON m.ModelDeploymentId=s.ModelDeploymentId JOIN AI.Provider p ON p.ProviderId=m.ProviderId WHERE s.TenantId=@tenantId AND s.ModelSetupCatalogId=@DefaultModelId AND s.IsActive=1 AND s.IsDeleted=0 AND m.IsActive=1 AND m.IsDeleted=0 AND p.IsActive=1 AND p.IsDeleted=0 AND p.ProviderTypeCode=N'AZURE_OPENAI' AND m.CapabilityCode=N'CHAT' AND m.MaximumOutputTokens>=@MaximumOutputTokens AND m.ContextWindowTokens>=@MaximumOutputTokens;
IF @primary IS NULL THROW 51000,'Default model is unavailable or output limit exceeds deployment capacity.',1;
IF @FallbackModelId=@DefaultModelId THROW 51000,'Fallback must differ from the default model.',1;
IF @FallbackModelId IS NOT NULL BEGIN SELECT @fallback=m.ModelDeploymentId FROM AI.ModelSetupCatalog s WITH(UPDLOCK,HOLDLOCK) JOIN AI.ModelDeployment m ON m.ModelDeploymentId=s.ModelDeploymentId JOIN AI.Provider p ON p.ProviderId=m.ProviderId WHERE s.TenantId=@tenantId AND s.ModelSetupCatalogId=@FallbackModelId AND s.IsActive=1 AND s.IsDeleted=0 AND m.IsActive=1 AND m.IsDeleted=0 AND p.IsActive=1 AND p.IsDeleted=0 AND m.MaximumOutputTokens>=@MaximumOutputTokens AND p.ProviderTypeCode=N'AZURE_OPENAI' AND m.CapabilityCode=N'CHAT'; IF @fallback IS NULL THROW 51000,'Fallback model is unavailable or output limit exceeds capacity.',1; END;
IF EXISTS(SELECT 1 FROM AI.ModuleModelSetup WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND FeaturePolicyId=@FeaturePolicyId AND IsDeleted=0 AND (@id IS NULL OR ModuleModelSetupId<>@id)) THROW 51000,'A default mapping already exists for this feature. Edit it instead.',1;
IF @id IS NULL INSERT AI.ModuleModelSetup(TenantId,FeaturePolicyId,DefaultModelId,FallbackModelId,Temperature,MaximumOutputTokens,TimeoutSeconds,RequiresHumanReview,IsEnabled,Description,CreatedByUserId) VALUES(@tenantId,@FeaturePolicyId,@DefaultModelId,@FallbackModelId,@Temperature,@MaximumOutputTokens,@TimeoutSeconds,@RequiresHumanReview,@IsEnabled,@Description,@userId);
ELSE BEGIN UPDATE AI.ModuleModelSetup SET DefaultModelId=@DefaultModelId,FallbackModelId=@FallbackModelId,Temperature=@Temperature,MaximumOutputTokens=@MaximumOutputTokens,TimeoutSeconds=@TimeoutSeconds,RequiresHumanReview=@RequiresHumanReview,IsEnabled=@IsEnabled,Description=@Description,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@userId WHERE TenantId=@tenantId AND ModuleModelSetupId=@id AND FeaturePolicyId=@FeaturePolicyId AND RowVersion=@RowVersion AND IsDeleted=0; IF @@ROWCOUNT<>1 THROW 51000,'Mapping changed or is inaccessible. Refresh before saving.',1; END;
UPDATE AI.FeaturePolicy SET PrimaryModelDeploymentId=@primary,FallbackModelDeploymentId=@fallback,Temperature=@Temperature,MaximumOutputTokens=@MaximumOutputTokens,TimeoutSeconds=@TimeoutSeconds,RequiresHumanReview=@RequiresHumanReview,IsEnabled=@IsEnabled,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@userId WHERE TenantId=@tenantId AND FeaturePolicyId=@FeaturePolicyId;", new { tenantId, userId, id, request.FeaturePolicyId, request.DefaultModelId, request.FallbackModelId, request.Temperature, request.MaximumOutputTokens, request.TimeoutSeconds, request.RequiresHumanReview, request.IsEnabled, request.Description, request.RowVersion }, tx, cancellationToken: ct));
        tx.Commit();
    }
    public async Task DeleteAsync(Guid tenantId, Guid userId, Guid id, bool model, byte[] rowVersion, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        using var tx = c.BeginTransaction();
        var sql = model ? @"
IF EXISTS(SELECT 1 FROM AI.ModuleModelSetup WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND IsDeleted=0 AND (DefaultModelId=@id OR FallbackModelId=@id)) THROW 51000,'This model is assigned. Change or remove its module mappings first.',1;
IF EXISTS(SELECT 1 FROM AI.FeaturePolicy f JOIN AI.ModelSetupCatalog s ON s.TenantId=f.TenantId AND (s.ModelDeploymentId=f.PrimaryModelDeploymentId OR s.ModelDeploymentId=f.FallbackModelDeploymentId) WHERE s.TenantId=@tenantId AND s.ModelSetupCatalogId=@id AND f.IsDeleted=0 AND f.IsEnabled=1) THROW 51000,'This model is referenced by an enabled runtime policy.',1;
UPDATE AI.ModelSetupCatalog SET IsDeleted=1,IsActive=0,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@userId WHERE TenantId=@tenantId AND ModelSetupCatalogId=@id AND RowVersion=@rowVersion AND IsDeleted=0;
IF @@ROWCOUNT<>1 THROW 51000,'Model changed or is inaccessible. Refresh before deleting.',1;" : @"
DECLARE @feature uniqueidentifier;
SELECT @feature=FeaturePolicyId FROM AI.ModuleModelSetup WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND ModuleModelSetupId=@id AND RowVersion=@rowVersion AND IsDeleted=0;
IF @feature IS NULL THROW 51000,'Mapping changed or is inaccessible. Refresh before deleting.',1;
UPDATE AI.ModuleModelSetup SET IsDeleted=1,IsEnabled=0,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@userId WHERE TenantId=@tenantId AND ModuleModelSetupId=@id;
UPDATE AI.FeaturePolicy SET IsEnabled=0,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@userId WHERE TenantId=@tenantId AND FeaturePolicyId=@feature;";
        await c.ExecuteAsync(new CommandDefinition(sql, new { tenantId, userId, id, rowVersion }, tx, cancellationToken: ct));
        tx.Commit();
    }
}
