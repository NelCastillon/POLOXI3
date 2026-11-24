using Legal.Application.Features.Intelligence;

namespace Legal.Application.Features.Intelligence.Decision;

public sealed record CompetingOutcomeComparison(Guid CandidateId, string CandidateName, Guid LeaderId, string LeaderName, string? ContractCode, IReadOnlyList<CompetingOutcomeFactorComparison> Factors);

public sealed record CompetingOutcomeFactorComparison(string FactorName, string? FactorId, string? Proposition, string Status, string VerificationStatus, decimal? LeaderScore, decimal? CandidateScore, IReadOnlyList<string> LeaderRelationships, IReadOnlyList<string> CandidateRelationships, IReadOnlyList<string> Conflicts, string ReviewTask, IReadOnlyList<WideFactorReferenceDto> Sources)
{
    public string? Requirement { get; init; }
    public string? AdmissionState { get; init; }
    public string? BindingAdmissibility { get; init; }
    public string? Explanation { get; init; }
}

public static class CompetingOutcomeComparisonProjector
{
    public static IReadOnlyList<CompetingOutcomeFactorComparison> ProjectCandidate(WideCandidateDto candidate, IReadOnlyCollection<WideCandidateDto> candidates, WideFactorInventoryDto? inventory)
    {
        var edges = Edges(inventory, candidate, candidates);
        var factors = inventory?.Factors.ToArray() ?? [];
        var targets = factors.Select(f => (Name: f.FactorName, Id: (string?)f.FactorId))
            .Concat(Scores(candidate).Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(n => !factors.Any(f => string.Equals(f.FactorName, n, StringComparison.OrdinalIgnoreCase)))
                .Select(n => (Name: n, Id: (string?)null)));
        var output = new List<CompetingOutcomeFactorComparison>();
        foreach (var target in targets)
        {
            var matches = factors.Where(f => string.Equals(f.FactorId, target.Id, StringComparison.OrdinalIgnoreCase)).ToArray();
            var factor = target.Id is not null && matches.Length == 1 ? matches[0] : null;
            var relations = factor is null ? [] : edges.Where(e => string.Equals(e.FactorId, factor.FactorId, StringComparison.OrdinalIgnoreCase)).ToArray();
            var conflicts = factor?.Contradictions.ToArray() ?? [];
            var admitted = factor?.CountsTowardEvidenceScore == true && conflicts.Length == 0;
            var status = conflicts.Length > 0 ? "RECORDED_CONFLICT" : factor is null || relations.Length == 0 ? "UNRESOLVED_RELEVANCE" : !admitted ? "UNVERIFIED_BASIS" : relations.Any(r => r.RelationType.Equals("DEFEATS", StringComparison.OrdinalIgnoreCase)) ? "SUPPORTED_ADVERSE_RELATION" : "ADMITTED_FACTOR_RELATION";
            var explanation = new System.Text.StringBuilder();
            explanation.Append("For ‘").Append(candidate.DisplayName).Append("’, ");
            if (factor is null)
                explanation.Append("this scored dimension or child proposition has no uniquely identified saved factor. Its score cannot establish a factual proposition or explain why this outcome should prevail.");
            else
            {
                explanation.Append("the record identifies ‘").Append(factor.FactorName).Append("’ as ").Append(factor.FactorType).Append(" / ").Append(factor.NodeKind).Append(". What must be established or considered: ").Append(factor.Requirement).Append(". ");
                explanation.Append(string.IsNullOrWhiteSpace(factor.ActualValue) ? "No case-specific value is saved. " : $"The saved value is: {factor.ActualValue}. ");
                explanation.Append("Availability: ").Append(factor.Availability).Append("; verification: ").Append(factor.VerificationStatus).Append("; admission: ").Append(factor.EvidenceAdmissionState).Append("; proposition binding: ").Append(factor.BindingAdmissibility).Append(". ");
                foreach (var relation in relations)
                {
                    explanation.Append("Recorded candidate-specific ").Append(relation.RelationType).Append(" relationship: ").Append(relation.Rationale ?? "No rationale was saved.").Append(' ');
                    explanation.Append(relation.RelationType.ToUpperInvariant() switch
                    {
                        "SUPPORTS" => admitted ? "This admitted relationship is recorded as support for this outcome; it does not alone establish the requested legal disposition. " : "This is a proposed supportive basis, not established evidence for the outcome. ",
                        "DEFEATS" => admitted ? "This admitted relationship weighs against the outcome and must be addressed before relying on its leading position. " : "This adverse relationship remains unverified; it is not established counterevidence. ",
                        "REQUIRED" => "This is a prerequisite, not independent support; the recorded proof and applicability must satisfy it. ",
                        "CONDITIONAL" => "The effect is conditional; confirm the recorded condition rather than treating the factor as unconditional support. ",
                        "NOT_APPLICABLE" => "The saved relationship marks this factor inapplicable to the outcome; do not count it as affirmative support. ",
                        _ => "The relationship does not by itself establish affirmative support or opposition. "
                    });
                }
                if (relations.Length == 0) explanation.Append("No validated candidate-specific link is saved. This factor is disclosed for completeness, not attributed to the leader as support. ");
                if (conflicts.Length > 0) explanation.Append("Conflicting accounts are recorded; the proposition must not be treated as established until the conflicts are reconciled. ");
                if (factor.References.Count == 0) explanation.Append("No source reference is attached to this factor. ");
                else explanation.Append("The attached references disclose the recorded source basis; source existence or topical relevance does not establish proposition support or legal applicability. ");
            }
            var task = string.Join(" ", new[] { factor?.VerificationObligation, factor?.MissingInformation }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
            if (string.IsNullOrWhiteSpace(task)) task = $"Review whether ‘{target.Name}’ satisfies its recorded requirement for ‘{candidate.DisplayName}’, using the underlying source and applicable authority.";
            if (relations.Length == 0) task += " Establish or rule out a validated candidate-specific relationship.";
            if (conflicts.Length > 0) task += " Reconcile each conflicting account against its source, date and proposition before reliance.";
            output.Add(new(target.Name, factor?.FactorId, factor?.ActualValue, status, factor?.VerificationStatus ?? "UNAVAILABLE", Score(candidate, target.Name), null, relations.Select(Describe).ToArray(), [], conflicts, task, factor?.References.ToArray() ?? [])
            {
                Requirement = factor?.Requirement,
                AdmissionState = factor?.EvidenceAdmissionState,
                BindingAdmissibility = factor?.BindingAdmissibility,
                Explanation = explanation.ToString().Trim()
            });
        }
        return output;
    }

    public static string ExplainCandidate(WideCandidateDto candidate, IReadOnlyList<CompetingOutcomeFactorComparison> factors)
    {
        var text = new System.Text.StringBuilder();
        text.Append(candidate.DisplayName).Append(" is first in its saved contract ranking, not a verified legal conclusion. The following analysis covers all ").Append(factors.Count).Append(" gathered factors, scored dimensions and child propositions. ");
        text.Append("Candidate-specific relationships—not score magnitude—identify the recorded supportive, adverse, required and conditional bases. Unlinked factors are disclosed without attributing support.\n\n");
        foreach (var factor in factors)
        {
            text.Append(factor.FactorName).Append(" [").Append(factor.Status).Append("]\n").Append(factor.Explanation).Append('\n');
            foreach (var conflict in factor.Conflicts) text.Append("Recorded conflict: ").Append(conflict).Append('\n');
            foreach (var source in factor.Sources)
            {
                text.Append("Source: ").Append(source.Label).Append(" | ").Append(source.Reference).Append(" | ").Append(source.VerificationState).Append('\n');
                if (!string.IsNullOrWhiteSpace(source.Excerpt)) text.Append("Saved passage: ").Append(source.Excerpt).Append('\n');
            }
            text.Append("Review task: ").Append(factor.ReviewTask).Append("\n\n");
        }
        return text.ToString().Trim();
    }

    public static IReadOnlyList<CompetingOutcomeComparison> Project(WideSearchResponse response)
        => Project(response.Candidates, response.DecisionInspector?.FactorInventory);

    public static IReadOnlyList<CompetingOutcomeComparison> Project(IReadOnlyCollection<WideCandidateDto> candidates, WideFactorInventoryDto? inventory)
    {
        var output = new List<CompetingOutcomeComparison>();
        foreach (var contract in candidates.GroupBy(c => c.DecisionContractCode?.Trim() ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var ordered = contract.OrderBy(c => c.IsConstraintViolation).ThenBy(c => c.RankNumber).ThenByDescending(c => c.CompositeScore).ToArray();
            if (ordered.Length < 2 || ordered[0].IsConstraintViolation) continue;
            var leader = ordered[0];
            var leaderEdges = Edges(inventory, leader, candidates);
            var linkedFactors = inventory?.Factors.Where(f => leaderEdges.Any(e => e.FactorId.Equals(f.FactorId, StringComparison.OrdinalIgnoreCase))).ToArray() ?? [];
            var targets = linkedFactors.Select(f => (Name: f.FactorName, Id: (string?)f.FactorId)).Concat(Scores(leader).Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).Where(n => !linkedFactors.Any(f => f.FactorName.Equals(n, StringComparison.OrdinalIgnoreCase))).Select(n => (Name: n, Id: (string?)null))).ToArray();
            foreach (var candidate in ordered.Skip(1))
            {
                var candidateEdges = Edges(inventory, candidate, candidates);
                var rows = new List<CompetingOutcomeFactorComparison>();
                foreach (var target in targets)
                {
                    var name = target.Name;
                    var matches = inventory?.Factors.Where(f => target.Id is not null ? f.FactorId.Equals(target.Id, StringComparison.OrdinalIgnoreCase) : string.Equals(f.FactorName, name, StringComparison.OrdinalIgnoreCase)).ToArray() ?? [];
                    var factor = matches.Length == 1 ? matches[0] : null;
                    var left = factor is null ? [] : leaderEdges.Where(e => e.FactorId.Equals(factor.FactorId, StringComparison.OrdinalIgnoreCase)).Select(Describe).ToArray();
                    var right = factor is null ? [] : candidateEdges.Where(e => e.FactorId.Equals(factor.FactorId, StringComparison.OrdinalIgnoreCase)).Select(Describe).ToArray();
                    var conflicts = factor?.Contradictions.ToArray() ?? [];
                    var adverse = factor is not null && candidateEdges.Any(e => e.FactorId.Equals(factor.FactorId, StringComparison.OrdinalIgnoreCase) && string.Equals(e.RelationType, "DEFEATS", StringComparison.OrdinalIgnoreCase));
                    var status = conflicts.Length > 0 ? "RECORDED_CONFLICT" : adverse && factor!.CountsTowardEvidenceScore ? "SUPPORTED_ADVERSE_RELATION" : factor is null || right.Length == 0 || !factor.CountsTowardEvidenceScore ? "UNRESOLVED_COMPARISON" : "SAVED_FACTOR_COMPARISON";
                    var task = factor?.VerificationObligation ?? factor?.MissingInformation;
                    if (string.IsNullOrWhiteSpace(task)) task = $"Verify the source-backed proposition for '{name}' and its separate effect on '{leader.DisplayName}' and '{candidate.DisplayName}'.";
                    if (right.Length == 0) task += " Establish the competing outcome's factor relationship; no validated relationship was saved.";
                    if (conflicts.Length > 0) task += " Reconcile the recorded conflicting values and source dates without assuming either account is established.";
                    rows.Add(new(name, factor?.FactorId, factor?.ActualValue, status, factor?.VerificationStatus ?? "UNAVAILABLE", Score(leader, name), Score(candidate, name), left, right, conflicts, task, factor?.References.ToArray() ?? []));
                }
                output.Add(new(candidate.WideCandidateId, candidate.DisplayName, leader.WideCandidateId, leader.DisplayName, candidate.DecisionContractCode, rows));
            }
        }
        return output;
    }

    private static WideCandidateFactorRelationDto[] Edges(WideFactorInventoryDto? inventory, WideCandidateDto candidate, IReadOnlyCollection<WideCandidateDto> candidates) =>
        inventory?.Relationships.Where(r => r.IsValidatedRelation && (string.Equals(r.CandidateId, candidate.WideCandidateId.ToString(), StringComparison.OrdinalIgnoreCase) || (!Guid.TryParse(r.CandidateId, out _) && candidates.Count(c => string.Equals(c.DisplayName, candidate.DisplayName, StringComparison.OrdinalIgnoreCase)) == 1 && string.Equals(r.CandidateTitle, candidate.DisplayName, StringComparison.OrdinalIgnoreCase)))).ToArray() ?? [];
    private static string Describe(WideCandidateFactorRelationDto relation) => $"{relation.RelationType}: {relation.Rationale ?? "No rationale saved"}";
    private static IEnumerable<(string Name, decimal Score)> Scores(WideCandidateDto candidate) => candidate.BranchScores.SelectMany(b => new[] { (b.BranchDisplayName, b.EvidenceScore) }.Concat(b.ChildScores.Select(c => (c.BranchDisplayName, c.EvidenceScore))));
    private static decimal? Score(WideCandidateDto candidate, string name)
    {
        var matches = Scores(candidate).Where(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length == 1 ? matches[0].Score : null;
    }
}
