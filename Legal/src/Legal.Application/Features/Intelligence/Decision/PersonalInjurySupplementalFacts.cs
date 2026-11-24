using System.ComponentModel.DataAnnotations;

namespace Legal.Application.Features.Intelligence.Decision;

public sealed record PersonalInjuryProfileFieldDto(string FieldCode, string SectionName, string Name, string Description, int MaxLength, int SortOrder);

public static class PersonalInjurySupplementalFacts
{
    public static void Validate(IReadOnlyDictionary<string, string?>? values, IReadOnlyList<PersonalInjuryProfileFieldDto> fields)
    {
        if (values is null) return;
        foreach (var pair in values)
        {
            var field = fields.FirstOrDefault(f => f.FieldCode == pair.Key);
            if (field is null) throw new ValidationException($"Unknown PI profile field: {pair.Key}.");
            if (pair.Value?.Length > field.MaxLength) throw new ValidationException($"{field.Name}: maximum {field.MaxLength} characters.");
        }
    }
}
