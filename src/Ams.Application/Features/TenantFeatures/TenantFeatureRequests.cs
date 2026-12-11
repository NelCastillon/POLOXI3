using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.TenantFeatures;

public sealed class OverrideTenantFeatureRequest : IValidatableObject
{
    [Required, StringLength(100)]
    public string    FeatureCode       { get; set; } = string.Empty;
    public bool      IsEnabled         { get; set; }
    public DateTime? EffectiveStartUtc { get; set; }
    public DateTime? EffectiveEndUtc   { get; set; }
    public string    SourceType        { get; set; } = "Override";

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (EffectiveStartUtc.HasValue && EffectiveEndUtc.HasValue && EffectiveEndUtc < EffectiveStartUtc)
            yield return new ValidationResult("End date cannot precede the start date.", [nameof(EffectiveEndUtc)]);
    }
}
