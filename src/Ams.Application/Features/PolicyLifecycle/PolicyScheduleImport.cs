using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace Ams.Application.Features.PolicyLifecycle;

public sealed class PolicyScheduleImportRequest
{
    public Guid TenantId { get; set; }
    public Guid PolicyId { get; set; }
    public Guid SourceDocumentId { get; set; }
    [Required, StringLength(250)] public string SourceReference { get; set; } = string.Empty;
    [Required, StringLength(10)] public string Format { get; set; } = string.Empty;
    [Required, StringLength(2_000_000)] public string Content { get; set; } = string.Empty;
    public bool Reinsurance { get; set; }
    public bool ConfirmVerifiedSource { get; set; }
}

public static class PolicyScheduleImport
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    public static IReadOnlyList<PolicyScheduleRecord> Parse(PolicyScheduleImportRequest request)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        if (request.TenantId == Guid.Empty || request.PolicyId == Guid.Empty || request.SourceDocumentId == Guid.Empty) throw new ValidationException("Tenant, policy, and a policy-linked source document are required.");
        var rows = request.Reinsurance ? ParseRows<PolicyReinsuranceRecord>(request).Cast<PolicyScheduleRecord>().ToArray() : ParseRows<PolicyLocationRecord>(request).Cast<PolicyScheduleRecord>().ToArray();
        if (rows.Length is < 1 or > 500) throw new ValidationException("Import must contain between 1 and 500 records.");
        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            if (row is PolicyLocationRecord l && l.PolicyLocationId != Guid.Empty || row is PolicyReinsuranceRecord r && r.PolicyReinsuranceId != Guid.Empty) throw new ValidationException($"Row {index + 1}: imports may create records only.");
            row.TenantId = request.TenantId; row.PolicyId = request.PolicyId; row.SourceDocumentId = request.SourceDocumentId; row.SourceReference = request.SourceReference; row.ConfirmVerifiedSource = true;
            var errors = new List<ValidationResult>();
            if (!Validator.TryValidateObject(row, new ValidationContext(row), errors, true)) throw new ValidationException($"Row {index + 1}: {string.Join(" ", errors.Select(x => x.ErrorMessage))}");
        }
        var keys = rows.Select(x => x is PolicyLocationRecord l ? l.LocationNumber.Trim() : $"{((PolicyReinsuranceRecord)x).AgreementReference.Trim()}|{((PolicyReinsuranceRecord)x).EffectiveDate:yyyy-MM-dd}");
        if (keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != rows.Length) throw new ValidationException("The file contains duplicate schedule references.");
        return rows;
    }

    private static IReadOnlyList<T> ParseRows<T>(PolicyScheduleImportRequest request) where T : PolicyScheduleRecord, new()
    {
        try
        {
            if (string.Equals(request.Format, "json", StringComparison.OrdinalIgnoreCase)) return JsonSerializer.Deserialize<List<T>>(request.Content, JsonOptions) ?? throw new ValidationException("JSON must contain an array of records.");
            if (!string.Equals(request.Format, "csv", StringComparison.OrdinalIgnoreCase)) throw new ValidationException("Only CSV and JSON files are supported.");
            using var reader = new StringReader(request.Content);
            using var parser = new TextFieldParser(reader) { TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true };
            parser.SetDelimiters(",");
            var headers = parser.ReadFields() ?? throw new ValidationException("CSV headers are required.");
            if (headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Length) throw new ValidationException("CSV headers must be unique.");
            var properties = headers.Select(h => typeof(T).GetProperty(h.Trim(), BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase) ?? throw new ValidationException($"Unknown CSV column: {h}.")).ToArray();
            var rows = new List<T>();
            while (!parser.EndOfData)
            {
                if (rows.Count >= 500) throw new ValidationException("Import cannot exceed 500 records.");
                var fields = parser.ReadFields()!;
                if (fields.Length != headers.Length) throw new ValidationException($"CSV row {rows.Count + 2} has an unexpected column count.");
                var row = new T();
                for (var index = 0; index < fields.Length; index++)
                {
                    var property = properties[index]; var value = fields[index]; var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                    if (string.IsNullOrWhiteSpace(value) && type != typeof(string)) continue;
                    object converted = type == typeof(Guid) ? Guid.Parse(value) : type == typeof(byte[]) ? Convert.FromBase64String(value) : type == typeof(DateOnly) ? DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture) : type == typeof(DateTime) ? DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture) : Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
                    property.SetValue(row, converted);
                }
                rows.Add(row);
            }
            return rows;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidCastException or MalformedLineException or OverflowException)
        { throw new ValidationException($"Import parsing failed: {ex.Message}", ex); }
    }
}
