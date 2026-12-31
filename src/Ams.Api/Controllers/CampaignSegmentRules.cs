using System.Globalization;
using System.Text.RegularExpressions;
using Dapper;

namespace Ams.Api.Controllers;

internal static class CampaignSegmentRules
{
    private static readonly Regex RulePattern = new(@"^(Status|Type|Policies)\s*(>=|<=|=|>|<)\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static (string Predicate, DynamicParameters Parameters) Compile(string? rules)
    {
        if (string.IsNullOrWhiteSpace(rules)) throw new ArgumentException("Add at least one supported segment rule.");
        if (string.Equals(rules.Trim(), "All contacts", StringComparison.OrdinalIgnoreCase)) return ("1=1", new());

        var filters = rules.Split('|', StringSplitOptions.TrimEntries);
        if (filters.Length > 20) throw new ArgumentException("Use at most 20 segment rules.");
        var parameters = new DynamicParameters();
        var predicates = new List<string>();
        foreach (var filter in filters)
        {
            var match = RulePattern.Match(filter);
            if (!match.Success) throw new ArgumentException($"Unsupported rule: {filter}. Use Status = value, Type = value, or Policies >= count.");
            var field = match.Groups[1].Value.ToUpperInvariant();
            var op = match.Groups[2].Value;
            var value = match.Groups[3].Value.Trim();
            var key = $"Rule{predicates.Count}";
            if (field == "POLICIES" && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            {
                parameters.Add(key, count);
                predicates.Add($"(SELECT COUNT(*) FROM Submissions.BoundPolicy p WHERE p.TenantId=a.TenantId AND p.AccountId=a.AccountId AND p.IsDeleted=0) {op} @{key}");
            }
            else if ((field is "STATUS" or "TYPE") && op == "=" && value.Length is > 0 and <= 50)
            {
                parameters.Add(key, value);
                predicates.Add($"{(field == "STATUS" ? "a.StatusCode" : "a.AccountTypeCode")} = @{key}");
            }
            else throw new ArgumentException($"Invalid value or operator in segment rule: {filter}.");
        }

        return (string.Join(" AND ", predicates), parameters);
    }

}