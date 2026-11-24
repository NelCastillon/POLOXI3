namespace Legal.Application.Features.Intelligence.Decision;

public static class NextInformationRequirements
{
    public static IReadOnlyList<ResolutionRequirement> Merge(IReadOnlyList<ResolutionRequirement> existing, WideSearchResponse? response)
        => Merge(existing, response?.Candidates ?? [], response?.DecisionInspector?.FactorInventory);

    public static IReadOnlyList<ResolutionRequirement> Merge(IReadOnlyList<ResolutionRequirement> existing, IReadOnlyCollection<WideCandidateDto> candidates, WideFactorInventoryDto? inventory)
    {
        if (inventory is null) return existing;
        var output = existing.ToDictionary(r => r.PropositionId);
        foreach (var factor in inventory.Factors)
        {
            var relations = inventory.Relationships.Where(r => r.IsValidatedRelation && string.Equals(r.FactorId, factor.FactorId, StringComparison.OrdinalIgnoreCase)
                && candidates.Any(c => string.Equals(r.CandidateId, c.WideCandidateId.ToString(), StringComparison.OrdinalIgnoreCase)
                    || (!Guid.TryParse(r.CandidateId, out _) && candidates.Count(x => string.Equals(x.DisplayName, r.CandidateTitle, StringComparison.OrdinalIgnoreCase)) == 1 && string.Equals(c.DisplayName, r.CandidateTitle, StringComparison.OrdinalIgnoreCase)))).ToArray();
            var unresolved = !factor.CountsTowardEvidenceScore || factor.Contradictions.Count > 0 || relations.Length == 0
                || !string.IsNullOrWhiteSpace(factor.VerificationObligation) || !string.IsNullOrWhiteSpace(factor.MissingInformation)
                || !string.Equals(factor.Availability, "AVAILABLE", StringComparison.OrdinalIgnoreCase);
            if (!unresolved) continue;
            var id = Guid.TryParse(factor.FactorId, out var parsed) ? parsed : RequiredFactorFrontier.DeterministicFactorId("SAVED_FACTOR_REVIEW", factor.FactorId);
            var effects = relations.Select(r => $"{r.CandidateTitle} | {r.RelationType}{(r.IsRequired ? " (required)" : "")}: {r.Rationale ?? "No rationale saved"}").ToArray();
            var sought = new List<string>();
            if (!string.IsNullOrWhiteSpace(factor.VerificationObligation)) sought.Add(factor.VerificationObligation);
            if (!string.IsNullOrWhiteSpace(factor.MissingInformation)) sought.Add(factor.MissingInformation);
            sought.Add($"Establish or assess the recorded requirement: {factor.Requirement}.");
            if (!string.IsNullOrWhiteSpace(factor.ActualValue)) sought.Add($"Corroborate the saved value ‘{factor.ActualValue}’ without treating it as established solely because it was supplied.");
            else sought.Add("Obtain the missing case-specific value and its underlying source; absence of a value is not contrary evidence.");
            if (factor.Contradictions.Count > 0) sought.Add("Reconcile each recorded conflicting account against the original source, event date and version; state what remains disputed.");
            if (relations.Length == 0) sought.Add("Determine which same-contract outcomes this factor affects and establish a validated relationship before attributing support or opposition.");
            if (factor.References.Count > 0)
                sought.Add("Review the attached source references and exact passages; assess authenticity, proposition support and applicability separately.");
            else sought.Add("No source reference is saved; identify and obtain the underlying record before relying on this proposition.");
            var question = factor.Contradictions.Count > 0 ? $"Resolve conflicting accounts for {factor.FactorName}" : $"Establish the missing or unverified basis for {factor.FactorName}";
            if (output.TryGetValue(id, out var current))
            {
                output[id] = current with
                {
                    FactorId = factor.FactorId,
                    CurrentValue = factor.ActualValue,
                    Requirement = factor.Requirement,
                    MissingInformation = current.MissingInformation + "\n" + string.Join("\n", sought.Distinct()),
                    CandidateEffects = current.CandidateEffects.Concat(effects).Distinct().ToArray(),
                    ContradictingEvidence = current.ContradictingEvidence.Concat(factor.Contradictions).Distinct().ToArray(),
                    Sources = current.Sources.Concat(factor.References).Distinct().ToArray()
                };
            }
            else
            {
                output[id] = new(id, factor.FactorName, [], question, string.Join("\n", sought.Distinct()), factor.Availability, factor.VerificationStatus,
                    [], factor.Contradictions.ToArray(), 0m, 0m, 0m)
                {
                    PriorityBasis = "SAVED_FACTOR_REVIEW",
                    FactorId = factor.FactorId,
                    CurrentValue = factor.ActualValue,
                    Requirement = factor.Requirement,
                    CandidateEffects = effects,
                    Sources = factor.References.ToArray()
                };
            }
        }
        foreach (var id in output.Keys.ToArray())
        {
            var request = output[id];
            var relevance = new List<string>();
            var hasDefeat = false;
            foreach (var candidate in candidates.Where(c => !c.IsConstraintViolation))
            {
                var links = CandidateChallengeProjector.Relations(candidate, candidates, inventory, request.FactorId ?? request.PropositionId.ToString());
                if (links.Length == 0) continue;
                var adverse = links.Where(r => r.RelationType.Equals("DEFEATS", StringComparison.OrdinalIgnoreCase) || r.IsRequired || r.RelationType.Equals("REQUIRED", StringComparison.OrdinalIgnoreCase)).ToArray();
                hasDefeat |= adverse.Length > 0;
                var peers = candidates.Where(c => !c.IsConstraintViolation && c.WideCandidateId != candidate.WideCandidateId && string.Equals(c.DecisionContractCode?.Trim() ?? "", candidate.DecisionContractCode?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)).ToArray();
                foreach (var link in links)
                {
                    relevance.Add($"{candidate.DisplayName}: {link.RelationType} — {link.Rationale ?? "No substantive rationale saved"}. Evidence request: {request.MissingInformation}");
                    foreach (var peer in peers)
                    {
                        var peerLinks = CandidateChallengeProjector.Relations(peer, candidates, inventory, link.FactorId);
                        relevance.Add(peerLinks.Length == 0
                            ? $"Same-contract alternative ‘{peer.DisplayName}’ has no validated link for this factor; its comparative effect remains unresolved."
                            : $"Same-contract alternative ‘{peer.DisplayName}’: {string.Join("; ", peerLinks.Select(r => r.RelationType + " — " + (r.Rationale ?? "No rationale saved")))}. Different relationship roles identify a comparison to test, not a calculated ranking change.");
                    }
                }
            }
            if (relevance.Count > 0 || request.FactorId is not null)
                output[id] = request with { RankingRelevance = relevance.Distinct().ToArray(), HasCandidateDefeatingCondition = hasDefeat, FlipPointUnavailableReason = CandidateChallengeProjector.NoSensitivityReason };
        }
        return output.Values.OrderBy(r => r.PriorityBasis == "SAVED_FACTOR_REVIEW").ThenByDescending(r => r.LegalAdv).ThenByDescending(r => r.HasCandidateDefeatingCondition).ThenBy(r => r.PropositionId).ToArray();
    }
}
