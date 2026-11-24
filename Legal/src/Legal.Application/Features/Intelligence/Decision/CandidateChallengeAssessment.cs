namespace Legal.Application.Features.Intelligence.Decision;

public sealed record CandidateChallengeAssessment(string Counterargument, string RankingSensitiveEvidence, string FlipPointUnavailableReason);

public static class CandidateChallengeProjector
{
    public const string NoSensitivityReason = "No numerical flip point was calculated for this saved Wide comparison. The record does not contain an evidence-to-score sensitivity model or counterfactual recomputation of both same-contract candidates. A composite-score margin is not a threshold for causation, fault, damages or proof strength.";

    public static CandidateChallengeAssessment Project(WideCandidateDto candidate, IReadOnlyCollection<WideCandidateDto> candidates, WideFactorInventoryDto? inventory)
    {
        var counter = new System.Text.StringBuilder();
        var information = new System.Text.StringBuilder();
        var factors = CompetingOutcomeComparisonProjector.ProjectCandidate(candidate, candidates, inventory);
        var conditions = 0;
        foreach (var factor in factors)
        {
            var relations = Relations(candidate, candidates, inventory, factor.FactorId);
            var defeats = relations.Where(r => r.RelationType.Equals("DEFEATS", StringComparison.OrdinalIgnoreCase)).ToArray();
            var required = relations.Any(r => r.IsRequired || r.RelationType.Equals("REQUIRED", StringComparison.OrdinalIgnoreCase));
            var unresolved = factor.Status is "RECORDED_CONFLICT" or "UNVERIFIED_BASIS" or "UNRESOLVED_RELEVANCE"
                || inventory?.Factors.Any(f => f.FactorId == factor.FactorId && (!string.IsNullOrWhiteSpace(f.VerificationObligation) || !string.IsNullOrWhiteSpace(f.MissingInformation))) == true;
            if (defeats.Length == 0 && !(required && unresolved)) continue;
            conditions++;
            counter.Append(factor.FactorName).Append(" — ");
            if (defeats.Length > 0)
            {
                counter.Append("Recorded candidate-specific defeating condition for ‘").Append(candidate.DisplayName).Append("’: ");
                foreach (var defeat in defeats) counter.Append(defeat.Rationale ?? "No substantive rationale was saved; the DEFEATS label alone does not explain the legal condition.").Append(' ');
                counter.Append("The proposition to test is ‘").Append(factor.Proposition ?? factor.FactorName).Append("’. ");
                counter.Append(unresolved ? "This is a conditional counterargument, not an established defeating fact. " : "The saved admitted relationship is adverse; legal applicability and the requested disposition still require review. ");
            }
            if (required && unresolved)
                counter.Append("If the required condition ‘").Append(factor.Requirement ?? factor.FactorName).Append("’ cannot be established, the recorded prerequisite for this candidate remains unsatisfied. Missing evidence does not prove that the condition is false. ");
            counter.Append("Verification: ").Append(factor.VerificationStatus).Append(".\n");
            foreach (var conflict in factor.Conflicts) counter.Append("Conflicting account: ").Append(conflict).Append('\n');
            foreach (var source in factor.Sources)
            {
                counter.Append("Source to test: ").Append(source.Label).Append(" | ").Append(source.Reference).Append(" | ").Append(source.VerificationState).Append('\n');
                if (!string.IsNullOrWhiteSpace(source.Excerpt)) counter.Append("Saved passage: ").Append(source.Excerpt).Append('\n');
            }
            counter.Append("Evidence needed to resolve this condition: ").Append(factor.ReviewTask).Append("\n\n");
            information.Append(factor.FactorName).Append(": ").Append(factor.ReviewTask).Append(" Candidate relevance: ");
            foreach (var relation in relations) information.Append(relation.RelationType).Append(" — ").Append(relation.Rationale ?? "No rationale saved").Append("; ");
            information.Append("Resolving this condition could affect the candidate's recorded basis, but the change in rank has not been computed.\n\n");
        }
        if (conditions == 0)
            counter.Append("No validated candidate-specific DEFEATS condition or unresolved REQUIRED condition is saved for ‘").Append(candidate.DisplayName).Append("’. The strongest counterargument cannot be established from low branch scores or generic uncertainty. Obtain a validated adverse/prerequisite link and its underlying source before claiming a defeating condition.");
        if (information.Length == 0)
            information.Append("No missing-evidence target is linked to a validated defeating or unresolved required condition for this candidate. The record cannot identify which evidence would most change its ranking. Establish candidate-specific relevance and compute sensitivity before making that claim.");
        else
            information.Append("These are candidate-relevant evidence obligations, not a quantified ordering of ranking changes. The separate information frontier uses saved IV/ADV where available; no counterfactual rank-change magnitude was calculated.");
        var peers = candidates.Where(c => !c.IsConstraintViolation && string.Equals(c.DecisionContractCode?.Trim() ?? "", candidate.DecisionContractCode?.Trim() ?? "", StringComparison.OrdinalIgnoreCase) && c.WideCandidateId != candidate.WideCandidateId).ToArray();
        var reason = NoSensitivityReason + (peers.Length == 0 ? " No eligible same-contract alternative is saved for a crossover comparison." : " Missing evidence must first be verified and applied to the exact candidate-specific conditions before a valid counterfactual comparison can be made.");
        return new(counter.ToString().Trim(), information.ToString().Trim(), reason);
    }

    public static WideCandidateFactorRelationDto[] Relations(WideCandidateDto candidate, IReadOnlyCollection<WideCandidateDto> candidates, WideFactorInventoryDto? inventory, string? factorId) =>
        inventory?.Relationships.Where(r => factorId is not null && string.Equals(r.FactorId, factorId, StringComparison.OrdinalIgnoreCase) && r.IsValidatedRelation
            && (string.Equals(r.CandidateId, candidate.WideCandidateId.ToString(), StringComparison.OrdinalIgnoreCase)
                || (!Guid.TryParse(r.CandidateId, out _) && candidates.Count(c => string.Equals(c.DisplayName, r.CandidateTitle, StringComparison.OrdinalIgnoreCase)) == 1 && string.Equals(r.CandidateTitle, candidate.DisplayName, StringComparison.OrdinalIgnoreCase)))).ToArray() ?? [];
}
