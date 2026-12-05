using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.AiConfig;

public sealed class ModelSetupModelRequest : IValidatableObject
{
    public Guid ModelDeploymentId { get; set; }
    [Required, StringLength(200)] public string DisplayName { get; set; } = string.Empty;
    [StringLength(2000)] public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public byte[]? RowVersion { get; set; }
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (ModelDeploymentId == Guid.Empty) yield return new("Select a deployment.", [nameof(ModelDeploymentId)]);
        if (RowVersion is not null && RowVersion.Length != 8) yield return new("Invalid concurrency token.", [nameof(RowVersion)]);
    }
}
public sealed class ModuleModelSetupRequest : IValidatableObject
{
    public Guid FeaturePolicyId { get; set; }
    public Guid DefaultModelId { get; set; }
    public Guid? FallbackModelId { get; set; }
    [Range(0, 2)] public decimal Temperature { get; set; }
    [Range(1, 1000000)] public int MaximumOutputTokens { get; set; }
    [Range(1, 600)] public int TimeoutSeconds { get; set; }
    public bool RequiresHumanReview { get; set; }
    public bool IsEnabled { get; set; }
    [StringLength(2000)] public string? Description { get; set; }
    public byte[]? RowVersion { get; set; }
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (FeaturePolicyId == Guid.Empty) yield return new("Select a module feature.", [nameof(FeaturePolicyId)]);
        if (DefaultModelId == Guid.Empty) yield return new("Select the default model.", [nameof(DefaultModelId)]);
        if (FallbackModelId == DefaultModelId) yield return new("Fallback must differ from the default.", [nameof(FallbackModelId)]);
        if (RowVersion is not null && RowVersion.Length != 8) yield return new("Invalid concurrency token.", [nameof(RowVersion)]);
    }
}
public sealed record ModelSetupDeployment(Guid ModelDeploymentId, string ModelCode, string DeploymentName, string ModelFamily, int ContextWindowTokens, int MaximumOutputTokens);
public sealed record ModelSetupFeature(Guid FeaturePolicyId, string ModuleCode, string FeatureCode, Guid? PrimaryModelDeploymentId, Guid? FallbackModelDeploymentId, decimal Temperature, int MaximumOutputTokens, int TimeoutSeconds, bool RequiresHumanReview, bool IsEnabled);
public sealed record ModelSetupModel(Guid ModelSetupCatalogId, Guid TenantId, Guid ModelDeploymentId, string DisplayName, string? Description, bool IsActive, string ModelCode, string DeploymentName, int ContextWindowTokens, int MaximumOutputTokens, DateTime CreatedDateUtc, Guid? CreatedByUserId, DateTime? ModifiedDateUtc, Guid? ModifiedByUserId, bool IsDeleted, byte[] RowVersion);
public sealed record ModuleModelSetup(Guid ModuleModelSetupId, Guid TenantId, Guid FeaturePolicyId, Guid DefaultModelId, Guid? FallbackModelId, string ModuleCode, string FeatureCode, string DefaultModelName, string? FallbackModelName, decimal Temperature, int MaximumOutputTokens, int TimeoutSeconds, bool RequiresHumanReview, bool IsEnabled, string? Description, DateTime CreatedDateUtc, Guid? CreatedByUserId, DateTime? ModifiedDateUtc, Guid? ModifiedByUserId, bool IsDeleted, byte[] RowVersion);
public sealed record ModelSetupData(IReadOnlyList<ModelSetupModel> Models, IReadOnlyList<ModuleModelSetup> Modules, IReadOnlyList<ModelSetupDeployment> Deployments, IReadOnlyList<ModelSetupFeature> Features);
