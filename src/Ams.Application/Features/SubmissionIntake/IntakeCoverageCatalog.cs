using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.SubmissionIntake;

public sealed class IntakeCoverageDefinition
{
    public Guid IntakeCoverageDefinitionId { get; set; }
    public Guid? LobId { get; set; }
    public string? LobName { get; set; }
    public string CoverageCode { get; set; } = string.Empty;
    public string CoverageName { get; set; } = string.Empty;
    public List<IntakeCoverageFieldDefinition> Fields { get; set; } = [];
}
public sealed class IntakeCoverageFieldDefinition
{
    public Guid IntakeCoverageDefinitionId { get; set; }
    public Guid TemplateFieldId { get; set; }
    public string FieldCode { get; set; } = string.Empty;
    public string FieldLabel { get; set; } = string.Empty;
    public string FieldValueTypeCode { get; set; } = string.Empty;
    public string UnitOfMeasureCode { get; set; } = string.Empty;
    public bool IsRequired { get; set; }
}
public class IntakeCoverageFieldValue : IValidatableObject
{
    [Required, StringLength(80)] public string FieldCode { get; set; } = string.Empty;
    [StringLength(1000)] public string? ValueText { get; set; }
    [Range(typeof(decimal), "-99999999999999999999", "99999999999999999999")] public decimal? ValueDecimal { get; set; }
    public bool? ValueBoolean { get; set; }
    public DateOnly? ValueDate { get; set; }
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if ((ValueText is null ? 0 : 1) + (ValueDecimal is null ? 0 : 1) + (ValueBoolean is null ? 0 : 1) + (ValueDate is null ? 0 : 1) != 1)
            yield return new("Provide exactly one typed value for each coverage field.");
        if (ValueDecimal.HasValue && decimal.Round(ValueDecimal.Value, 8) != ValueDecimal.Value)
            yield return new("Coverage field numbers support at most eight decimal places.");
        if (ValueText is not null && string.IsNullOrWhiteSpace(ValueText)) yield return new("Coverage field text must not be blank.");
    }
}
public static class IntakeCoverageValidator
{
    public static IntakeCoverageDefinition Validate(SubmissionCoverageValues values, Guid lobId, IReadOnlyList<IntakeCoverageDefinition> catalog)
    {
        Validator.ValidateObject(values, new(values), true);
        var definition = catalog.SingleOrDefault(d => d.IntakeCoverageDefinitionId == values.IntakeCoverageDefinitionId)
            ?? throw new ValidationException("Select a currently configured coverage type; re-analyze legacy coverage requests.");
        if (definition.LobId is null) throw new ValidationException($"Coverage '{definition.CoverageName}' needs a verified line-of-business mapping in intake coverage configuration.");
        if (definition.LobId != lobId) throw new ValidationException($"Coverage '{definition.CoverageName}' does not belong to the selected line of business.");
        if (values.Fields.Count > 100 || values.Fields.Select(f => f.FieldCode).Distinct(StringComparer.OrdinalIgnoreCase).Count() != values.Fields.Count)
            throw new ValidationException("Provide at most 100 unique configured fields per coverage.");
        foreach (var field in values.Fields)
        {
            Validator.ValidateObject(field, new(field), true);
            var matches = definition.Fields.Where(d => string.Equals(d.FieldCode, field.FieldCode, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1) throw new ValidationException($"Field '{field.FieldCode}' is not uniquely configured for '{definition.CoverageName}'.");
            var expected = matches[0];
            var valid = expected.FieldValueTypeCode.ToUpperInvariant() switch
            {
                "TEXT" => field.ValueText is not null,
                "DECIMAL" => field.ValueDecimal.HasValue,
                "NUMBER" => field.ValueDecimal.HasValue && decimal.Truncate(field.ValueDecimal.Value) == field.ValueDecimal.Value,
                "BOOLEAN" => field.ValueBoolean.HasValue,
                "DATE" => field.ValueDate.HasValue,
                _ => false
            };
            if (!valid) throw new ValidationException($"Field '{expected.FieldLabel}' requires configured type '{expected.FieldValueTypeCode}'.");
        }
        foreach (var required in definition.Fields.Where(f => f.IsRequired))
            if (!values.Fields.Any(v => string.Equals(v.FieldCode, required.FieldCode, StringComparison.OrdinalIgnoreCase)))
                throw new ValidationException($"Requested coverage '{definition.CoverageName}' requires '{required.FieldLabel}'.");
        return definition;
    }
}
