namespace Legal.Application.Features.Intelligence.Decision;

public static class RealPropertyScope
{
    public static bool RequiresReview(string? configuredSubtype, string? selectedSubtype) =>
        !string.IsNullOrWhiteSpace(configuredSubtype) && configuredSubtype != "*"
        && (string.IsNullOrWhiteSpace(selectedSubtype) || !MatchesSubtype(configuredSubtype, selectedSubtype));
    public static bool MatchesSubtype(string? configuredSubtype, string? selectedSubtype) =>
        string.IsNullOrWhiteSpace(configuredSubtype) || configuredSubtype == "*" || string.IsNullOrWhiteSpace(selectedSubtype)
        || configuredSubtype.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Contains(selectedSubtype.Trim(), StringComparer.OrdinalIgnoreCase);
}
