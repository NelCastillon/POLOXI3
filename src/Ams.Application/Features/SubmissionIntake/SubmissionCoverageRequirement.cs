using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.SubmissionIntake;

public class SubmissionCoverageValues : IValidatableObject
{
    public Guid? IntakeCoverageDefinitionId { get; set; }
    public List<IntakeCoverageFieldValue> Fields { get; set; } = [];
    [Range(typeof(decimal), "0", "999999999999")] public decimal? OccurrenceLimit { get; set; }
    [Range(typeof(decimal), "0", "999999999999")] public decimal? AggregateLimit { get; set; }
    [Range(typeof(decimal), "0", "999999999999")] public decimal? Sublimit { get; set; }
    [Range(typeof(decimal), "0", "999999999999")] public decimal? Deductible { get; set; }
    [Range(typeof(decimal), "0", "999999999999")] public decimal? Retention { get; set; }
    [StringLength(2000)] public string? CoveredOperations { get; set; }
    [StringLength(2000)] public string? FormsAndEndorsements { get; set; }
    [StringLength(2000)] public string? Exclusions { get; set; }
    [StringLength(2000)] public string? Conditions { get; set; }
    [StringLength(2000)] public string? SourceQuote { get; set; }

    public virtual IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var amounts = new[] { OccurrenceLimit, AggregateLimit, Sublimit, Deductible, Retention };
        if (Fields.Count == 0 && amounts.All(v => v is null) && new[] { CoveredOperations, FormsAndEndorsements, Exclusions, Conditions }.All(string.IsNullOrWhiteSpace))
            yield return new("At least one requested coverage term is required.");
        if (amounts.Any(v => v.HasValue && decimal.Round(v.Value, 2) != v.Value))
            yield return new("Coverage amounts must have no more than two decimal places.");
    }
}

public sealed class SubmissionLineCoverageRequirementRequest : SubmissionCoverageValues
{
    public Guid LobId { get; set; }
    public override IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var result in base.Validate(validationContext)) yield return result;
        if (LobId == Guid.Empty) yield return new("A canonical line of business is required.", [nameof(LobId)]);
    }
}
