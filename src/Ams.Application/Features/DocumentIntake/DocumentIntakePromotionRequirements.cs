using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ams.Application.Features.SubmissionIntake;

namespace Ams.Application.Features.DocumentIntake;

public static class DocumentIntakePromotionRequirements
{
    public static IReadOnlyCollection<string> Evaluate(IReadOnlyCollection<DocumentIntakeDraftFieldDto> fields, string? requiredFieldsJson)
    {
        var blockers = new List<string>();
        var properties = typeof(CreateSubmissionIntakeRequest).GetProperties()
            .Where(property => property.Name is not (nameof(CreateSubmissionIntakeRequest.TenantId)
                or nameof(CreateSubmissionIntakeRequest.AssignedToUserId) or nameof(CreateSubmissionIntakeRequest.CreatedByUserId)
                or nameof(CreateSubmissionIntakeRequest.SourceIdempotencyKey) or nameof(CreateSubmissionIntakeRequest.RawPayload)
                or nameof(CreateSubmissionIntakeRequest.Attachments)))
            .ToDictionary(property => "submission." + JsonNamingPolicy.CamelCase.ConvertName(property.Name), StringComparer.OrdinalIgnoreCase);
        var required = properties.Where(pair => pair.Value.IsDefined(typeof(RequiredAttribute)))
            .Select(pair => pair.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (string.IsNullOrWhiteSpace(requiredFieldsJson))
                throw new JsonException();
            var configured = JsonSerializer.Deserialize<string[]>(requiredFieldsJson) ?? throw new JsonException();
            foreach (var path in configured)
            {
                if (string.IsNullOrWhiteSpace(path) || !properties.ContainsKey(path))
                    blockers.Add($"Required-field configuration contains an unsupported field path: '{path}'. Correct the intake settings.");
                else
                    required.Add(path);
            }
        }
        catch (JsonException)
        {
            blockers.Add("Submission required-field settings must contain a JSON array of supported submission field paths.");
        }

        foreach (var (path, property) in properties)
        {
            var candidates = fields.Where(field => string.Equals(field.FieldPath, path, StringComparison.OrdinalIgnoreCase)).ToArray();
            var label = Regex.Replace(property.Name, "([a-z])([A-Z])", "$1 $2").ToLowerInvariant();
            if (candidates.Length > 1)
            {
                blockers.Add($"Multiple extracted values exist for {label}; reconcile them before promotion.");
                continue;
            }
            var field = candidates.SingleOrDefault();
            var reviewed = field?.ReviewStatusCode is DocumentIntakeReviewStatuses.Approved or DocumentIntakeReviewStatuses.Corrected;
            var text = reviewed ? field?.ReviewedValue ?? field?.NormalizedValue ?? field?.ExtractedValue : null;
            if (path == "submission.source" && field is null)
                text = "DocumentIntake";
            if (string.IsNullOrWhiteSpace(text))
            {
                if (required.Contains(path)) blockers.Add($"A reviewed {label} is required.");
                continue;
            }

            object value = text;
            if (property.PropertyType == typeof(DateTime?))
            {
                if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
                {
                    blockers.Add($"The reviewed {label} must be a valid date.");
                    continue;
                }
                value = date;
            }
            else if (property.PropertyType == typeof(decimal?))
            {
                if (!decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var number))
                {
                    blockers.Add($"The reviewed {label} must be a valid number.");
                    continue;
                }
                value = number;
            }
            foreach (var attribute in property.GetCustomAttributes<ValidationAttribute>())
            {
                if (!attribute.IsValid(value)) blockers.Add(attribute.FormatErrorMessage($"Reviewed {label}"));
            }
        }
        return blockers.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
