using Legal.Application.Features.Intelligence;
using Legal.Application.Features.Intelligence.Decision;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class CandidateChallengeAssessmentTests
{
    private static WideCandidateDto Candidate(string name, string contract = "A") => new(Guid.NewGuid(), 1, name, null, .75m, []) { DecisionContractCode = contract };
    private static WideFactorDto Factor(string id) => new("Fault allocation", "DOCUMENT", "Allocation disputed", "AVAILABLE", "UNVERIFIED", "Establish recoverable allocation", [], "Obtain original allocation evidence", id, "FACTUAL", "DOCUMENT", null, "VALID");

    [Fact]
    public void Defeating_condition_is_specific_and_conflicted_not_established()
    {
        var leader = Candidate("Granted in part");
        var factor = Factor("fault") with { Contradictions = ["Witness A: claimant crossed red", "Witness B: truck crossed red"], References = [new("DOCUMENT", "Witness statement", "page 3", null, "UNVERIFIED") { Excerpt = "The claimant entered against the signal." }] };
        var inventory = new WideFactorInventoryDto([factor], [new(leader.WideCandidateId.ToString(), leader.DisplayName, factor.FactorId, factor.FactorName, "DEFEATS", false, "The recorded allocation would defeat the requested recovery")], null!, 1, 0, 0);
        var assessment = CandidateChallengeProjector.Project(leader, [leader], inventory);
        Assert.Contains("The recorded allocation would defeat", assessment.Counterargument);
        Assert.Contains("conditional counterargument, not an established defeating fact", assessment.Counterargument);
        Assert.Contains("The claimant entered against the signal.", assessment.Counterargument);
        Assert.Contains("Obtain original allocation evidence", assessment.RankingSensitiveEvidence);
        Assert.Contains("No eligible same-contract alternative", assessment.FlipPointUnavailableReason);
        Assert.Contains("evidence-to-score sensitivity model", assessment.FlipPointUnavailableReason);
    }

    [Fact]
    public void Required_missing_evidence_is_not_proof_of_a_false_condition()
    {
        var leader = Candidate("Granted in part");
        var factor = Factor("required") with { ActualValue = null, Availability = "MISSING" };
        var inventory = new WideFactorInventoryDto([factor], [new(leader.WideCandidateId.ToString(), leader.DisplayName, factor.FactorId, factor.FactorName, "REQUIRED", true, "Recovery requires this element")], null!, 1, 0, 1);
        var result = CandidateChallengeProjector.Project(leader, [leader], inventory);
        Assert.Contains("recorded prerequisite", result.Counterargument);
        Assert.Contains("Missing evidence does not prove", result.Counterargument);
    }

    [Fact]
    public void Counterarguments_do_not_inherit_other_candidates_or_low_scores()
    {
        var leader = Candidate("Granted in part") with { BranchScores = [new("Causation", .1m)] };
        var other = Candidate("Other outcome", "B");
        var factor = Factor("fault");
        var inventory = new WideFactorInventoryDto([factor], [new(other.WideCandidateId.ToString(), other.DisplayName, factor.FactorId, factor.FactorName, "DEFEATS", false, "Other contract defeating condition")], null!, 2, 0, 0);
        var result = CandidateChallengeProjector.Project(leader, [leader, other], inventory);
        Assert.Contains("No validated candidate-specific DEFEATS", result.Counterargument);
        Assert.DoesNotContain("Other contract defeating condition", result.Counterargument);
        Assert.Contains("cannot identify which evidence would most change", result.RankingSensitiveEvidence);
    }

    [Fact]
    public void Adverse_relevance_breaks_only_equal_adv_ties_and_excludes_other_contract_comparisons()
    {
        var candidate = Candidate("Leader");
        var peer = Candidate("Alternative");
        var unrelated = Candidate("Unrelated", "B");
        var factor = Factor(Guid.NewGuid().ToString());
        var inventory = new WideFactorInventoryDto([factor], [new(candidate.WideCandidateId.ToString(), candidate.DisplayName, factor.FactorId, factor.FactorName, "DEFEATS", false, "Recovery defeated if this condition is established"), new(peer.WideCandidateId.ToString(), peer.DisplayName, factor.FactorId, factor.FactorName, "SUPPORTS", false, "Alternative supported")], null!, 3, 1, 0);
        ResolutionRequirement Request(Guid id, decimal adv) => new(id, "Target", [], "Resolve target", "Specific evidence", "ALLEGED", "UNVERIFIED", [], [], .8m, .5m, adv);
        var higher = Request(Guid.NewGuid(), .9m);
        var adverse = Request(Guid.Parse(factor.FactorId), .7m);
        var equal = Request(Guid.NewGuid(), .7m);
        var result = NextInformationRequirements.Merge([equal, adverse, higher], [candidate, peer, unrelated], inventory);
        Assert.Equal(higher.PropositionId, result[0].PropositionId);
        Assert.Equal(adverse.PropositionId, result[1].PropositionId);
        Assert.True(result[1].HasCandidateDefeatingCondition);
        Assert.Contains(result[1].RankingRelevance, s => s.Contains("Alternative supported"));
        Assert.DoesNotContain(result[1].RankingRelevance, s => s.Contains("Unrelated"));
        Assert.Equal(.7m, result[1].LegalAdv);
        Assert.Contains("not a threshold", result[1].FlipPointUnavailableReason);
    }
}
