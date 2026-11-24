using System.ComponentModel.DataAnnotations;
using System.Globalization;

namespace Legal.Application.Features.Intelligence.Decision;

public abstract record RealPropertyAuditDto
{
    public Guid? TenantId { get; init; }
    public DateTime CreatedDateUtc { get; init; }
    public Guid? CreatedByUserId { get; init; }
    public DateTime? ModifiedDateUtc { get; init; }
    public Guid? ModifiedByUserId { get; init; }
    public bool IsDeleted { get; init; }
}

public sealed record RealPropertySectionDto : RealPropertyAuditDto
{
    public string SectionCode { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string? SubtypeCode { get; init; }
    public int SortOrder { get; init; }
}
public sealed record RealPropertyFieldDto : RealPropertyAuditDto
{
    public string FieldCode { get; init; } = "";
    public string SectionCode { get; init; } = "";
    public string Name { get; init; } = "";
    public string DataType { get; init; } = "";
    public bool IsRequired { get; init; }
    public int MaxLength { get; init; }
    public int SortOrder { get; init; }
}
public sealed record RealPropertyOptionDto : RealPropertyAuditDto
{
    public Guid OptionId { get; init; }
    public string FieldCode { get; init; } = "";
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public int SortOrder { get; init; }
}
public sealed record RealPropertyConfiguration(IReadOnlyList<RealPropertySectionDto> Sections, IReadOnlyList<RealPropertyFieldDto> Fields, IReadOnlyList<RealPropertyOptionDto> Options)
{
    public IReadOnlyList<RealPropertySourceDto> Sources { get; init; } = [];
    public IReadOnlyList<DecisionDomainPackDecisionContractDto> DecisionContracts { get; init; } = [];
}
public sealed record RealPropertyProfileDto : RealPropertyAuditDto
{
    public Guid ProfileId { get; init; }
    public Guid MatterId { get; init; }
    public byte[] RowVersion { get; init; } = [];
    [StringLength(60)] public string? DecisionContractCode { get; init; }
    [StringLength(4000)] public string? Summary { get; init; }
    public IReadOnlyList<RealPropertyRecordDto> Records { get; init; } = [];
}
public sealed record RealPropertyRecordDto : RealPropertyAuditDto
{
    public Guid? SourceVersionId { get; init; }
    public Guid? SourcePassageId { get; init; }
    public Guid RecordId { get; init; }
    public byte[] RowVersion { get; init; } = [];
    public Guid ProfileId { get; init; }
    public string? SectionSubtypeCode { get; init; }
    public bool RequiresScopeReview { get; init; }
    [Required, StringLength(60)] public string SectionCode { get; init; } = "";
    [Required, StringLength(200)] public string Title { get; init; } = "";
    [StringLength(1000)] public string? SourceReference { get; init; }
    public IReadOnlyList<RealPropertyValueDto> Values { get; init; } = [];
}
public sealed record RealPropertyValueDto : RealPropertyAuditDto
{
    public Guid ValueId { get; init; }
    public Guid RecordId { get; init; }
    [Required, StringLength(80)] public string FieldCode { get; init; } = "";
    [StringLength(4000)] public string? TextValue { get; init; }
    public DateTime? DateValue { get; init; }
    [Range(typeof(decimal), "-99999999999999.9999", "99999999999999.9999")] public decimal? NumberValue { get; init; }
    public string? DisplayValue => TextValue ?? DateValue?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? NumberValue?.ToString(CultureInfo.InvariantCulture);
}
public sealed record SaveRealPropertySummaryRequest([property: StringLength(4000)] string? Summary)
{
    public byte[]? ExpectedVersion { get; init; }
    [StringLength(60)] public string? DecisionContractCode { get; init; }
}
public sealed record SaveRealPropertyRecordRequest
{
    public Guid? SourceVersionId { get; init; }
    public Guid? SourcePassageId { get; init; }
    public byte[]? ExpectedVersion { get; init; }
    public Guid? RecordId { get; init; }
    [Required, StringLength(60)] public string SectionCode { get; init; } = "";
    [Required, StringLength(200)] public string Title { get; init; } = "";
    [StringLength(1000)] public string? SourceReference { get; init; }
    [Required] public IReadOnlyList<RealPropertyValueDto> Values { get; init; } = [];
}

public sealed record RealPropertyChangeDto : RealPropertyAuditDto
{
    public Guid ChangeId { get; init; }
    public Guid ProfileId { get; init; }
    public Guid? RecordId { get; init; }
    public string ChangeKind { get; init; } = "";
    public string? BeforeJson { get; init; }
    public string? AfterJson { get; init; }
}
public sealed class RealPropertyConflictException(string message) : Exception(message);
public sealed record RealPropertySourceDto
{
    public Guid SourceVersionId { get; init; }
    public Guid? SourcePassageId { get; init; }
    public string FileName { get; init; } = "";
    public int VersionNumber { get; init; }
    public int? PageNumber { get; init; }
    public string? SectionPath { get; init; }
}

public static class RealPropertyRecordValidation
{
    public static IReadOnlyList<string> Validate(SaveRealPropertyRecordRequest request, RealPropertyConfiguration configuration)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 200) errors.Add("Record title is required and must not exceed 200 characters.");
        if (request.SourceReference?.Length > 1000) errors.Add("Source reference must not exceed 1000 characters.");
        if (!configuration.Sections.Any(s => s.SectionCode == request.SectionCode)) errors.Add("Select an available dossier section.");
        if (request.Values is null) { errors.Add("Record values are required."); return errors; }
        var definitions = configuration.Fields.Where(f => f.SectionCode == request.SectionCode).ToDictionary(f => f.FieldCode);
        var values = request.Values.Where(v => v is not null).GroupBy(v => v.FieldCode).ToArray();
        if (values.Any(g => g.Count() != 1)) errors.Add("Each field must occur only once.");
        foreach (var value in request.Values)
        {
            if (value is null) { errors.Add("Record values must not contain null entries."); continue; }
            if (string.IsNullOrWhiteSpace(value.FieldCode)) { errors.Add("Field code is required."); continue; }
            if (!definitions.TryGetValue(value.FieldCode, out var field)) { errors.Add("Unknown field or field from another section."); continue; }
            var count = (value.TextValue is null ? 0 : 1) + (value.DateValue is null ? 0 : 1) + (value.NumberValue is null ? 0 : 1);
            if (count != 1) errors.Add($"{field.Name}: supply exactly one typed value.");
            if (field.DataType is "TEXT" or "MULTILINE" or "OPTION")
            {
                if (value.TextValue is null || value.DateValue is not null || value.NumberValue is not null) errors.Add($"{field.Name}: text value required.");
                if (value.TextValue?.Length > field.MaxLength) errors.Add($"{field.Name}: maximum {field.MaxLength} characters.");
                if (field.DataType == "OPTION" && !configuration.Options.Any(o => o.FieldCode == field.FieldCode && o.Code == value.TextValue)) errors.Add($"{field.Name}: select an available database option.");
            }
            else if (field.DataType == "DATE")
            {
                if (value.DateValue is null || value.TextValue is not null || value.NumberValue is not null || value.DateValue.Value.TimeOfDay != TimeSpan.Zero) errors.Add($"{field.Name}: date-only value required.");
            }
            else if (field.DataType == "NUMBER")
            {
                if (value.NumberValue is null || value.TextValue is not null || value.DateValue is not null || value.NumberValue.Value < -99999999999999.9999m || value.NumberValue.Value > 99999999999999.9999m || decimal.Round(value.NumberValue.Value, 4) != value.NumberValue.Value) errors.Add($"{field.Name}: numeric value must fit decimal(18,4).");
            }
            else errors.Add($"{field.Name}: unsupported field definition.");
        }
        foreach (var field in definitions.Values.Where(f => f.IsRequired))
            if (!request.Values.Any(v => v is not null && v.FieldCode == field.FieldCode && !string.IsNullOrWhiteSpace(v.DisplayValue))) errors.Add($"{field.Name} is required.");
        foreach (var (startCode, endCode) in new[] { ("LEASE_START", "LEASE_END"), ("LOSS_START", "LOSS_END"), ("RENT_PERIOD_START", "RENT_PERIOD_END"), ("RIGHT_USE_START", "RIGHT_USE_END") })
        {
            var start = request.Values.FirstOrDefault(v => v is not null && v.FieldCode == startCode)?.DateValue;
            var end = request.Values.FirstOrDefault(v => v is not null && v.FieldCode == endCode)?.DateValue;
            if (start.HasValue && end.HasValue && end < start)
                errors.Add($"{definitions.GetValueOrDefault(endCode)?.Name ?? endCode}: end date cannot precede the corresponding start date. Use separate records for conflicting date accounts.");
        }
        return errors;
    }
}
