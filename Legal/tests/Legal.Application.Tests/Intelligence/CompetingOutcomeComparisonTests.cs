using Legal.Application.Features.Intelligence;
using Legal.Application.Features.Intelligence.Decision;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class CompetingOutcomeComparisonTests
{
    [Fact]
    public void Leader_analysis_covers_all_gathered_factors_and_children_without_a_competitor()
    {
        var leader = new WideCandidateDto(Guid.NewGuid(), 1, "Granted in part", null, .75m,
            Enumerable.Range(1, 12).Select(i => new WideCandidateBranchScoreDto($"Dimension {i}", .8m) { ChildScores = [new($"Child {i}", .7m, .9m)] }).ToArray());
        var unlinked = new WideFactorDto("Death prerequisite", "MATTER", null, "MISSING", "UNVERIFIED", "Establish the death and proper claimant", [], "Obtain death and claimant records", "death", "LEGAL", "MATTER", null, "INCOMPLETE");
        var inventory = new WideFactorInventoryDto([unlinked], [], null!, 1, 0, 1);
        var factors = CompetingOutcomeComparisonProjector.ProjectCandidate(leader, [leader], inventory);
        Assert.Equal(25, factors.Count);
        Assert.All(factors, f => Assert.NotEmpty(f.ReviewTask));
        var death = factors.Single(f => f.FactorId == "death");
        Assert.Equal("UNRESOLVED_RELEVANCE", death.Status);
        Assert.Contains("not attributed to the leader as support", death.Explanation);
        var text = CompetingOutcomeComparisonProjector.ExplainCandidate(leader, factors);
        Assert.Contains("Child 12", text);
        Assert.Contains("Obtain death and claimant records", text);
        Assert.Contains("not a verified legal conclusion", text);
        Assert.DoesNotContain("partial relief is established", text);
    }

    [Fact]
    public void Leader_analysis_preserves_rationale_exact_passages_and_conflict_boundaries()
    {
        var leader = new WideCandidateDto(Guid.NewGuid(), 1, "Granted in part", null, .75m, []);
        var factor = new WideFactorDto("Comparative fault", "DOCUMENT", "Fault allocation is disputed", "AVAILABLE", "UNVERIFIED", "Establish the allocation from the evidence", [], null, "fault", "FACTUAL", "DOCUMENT", "witness.pdf", "VALID")
        {
            CountsTowardEvidenceScore = true,
            Contradictions = ["Witness A: truck crossed red", "Witness B: claimant crossed red"],
            References = [new("DOCUMENT", "Witness statement", "page 4", null, "UNVERIFIED") { Excerpt = "The truck entered after the signal changed." }]
        };
        var inventory = new WideFactorInventoryDto([factor], [new(leader.WideCandidateId.ToString(), leader.DisplayName, "fault", factor.FactorName, "SUPPORTS", false, "Allocation may affect recoverable damages")], null!, 1, 0, 0);
        var rows = CompetingOutcomeComparisonProjector.ProjectCandidate(leader, [leader], inventory);
        var row = Assert.Single(rows);
        Assert.Equal("RECORDED_CONFLICT", row.Status);
        Assert.Contains("proposed supportive basis, not established evidence", row.Explanation);
        Assert.Contains("must not be treated as established", row.Explanation);
        var text = CompetingOutcomeComparisonProjector.ExplainCandidate(leader, rows);
        Assert.Contains("Allocation may affect recoverable damages", text);
        Assert.Contains("Witness B: claimant crossed red", text);
        Assert.Contains("The truck entered after the signal changed.", text);
        Assert.Contains("page 4", text);
    }

    [Fact]
    public void Leader_analysis_does_not_inherit_other_candidates_or_unvalidated_relationships()
    {
        var leader = new WideCandidateDto(Guid.NewGuid(), 1, "Granted in part", null, .75m, []);
        var other = new WideCandidateDto(Guid.NewGuid(), 1, "Granted in full", null, .9m, []) { DecisionContractCode = "OTHER" };
        var factor = new WideFactorDto("Damages", "MATTER", "Claimed loss", "AVAILABLE", "SUPPLIED", "Verify recoverable loss", [], null, "loss", "ECONOMIC", "MATTER", null, "VALID") { CountsTowardEvidenceScore = true };
        var inventory = new WideFactorInventoryDto([factor], [new(other.WideCandidateId.ToString(), other.DisplayName, "loss", "Damages", "SUPPORTS", false, "Other candidate rationale"), new(leader.WideCandidateId.ToString(), leader.DisplayName, "loss", "Damages", "SUPPORTS", false, "Unvalidated rationale") { IsValidatedRelation = false }], null!, 2, 0, 0);
        var row = Assert.Single(CompetingOutcomeComparisonProjector.ProjectCandidate(leader, [leader, other], inventory));
        Assert.Empty(row.LeaderRelationships);
        Assert.Equal("UNRESOLVED_RELEVANCE", row.Status);
        Assert.DoesNotContain("Other candidate rationale", row.Explanation);
        Assert.DoesNotContain("Unvalidated rationale", row.Explanation);
    }

    [Fact]
    public void Uses_overview_leader_order_and_retains_distinct_linked_factor_ids()
    {
        var excluded = new WideCandidateDto(Guid.NewGuid(), 1, "Excluded", null, .9m, []) { IsConstraintViolation = true };
        var leader = new WideCandidateDto(Guid.NewGuid(), 2, "Leader", null, .8m, []);
        WideFactorDto Factor(string id) => new("Shared label", "MATTER", id, "AVAILABLE", "UNVERIFIED", "Verify proposition", [], null, id, "LEGAL", "MATTER", null, "VALID");
        var inventory = new WideFactorInventoryDto([Factor("a"), Factor("b")], [new(leader.WideCandidateId.ToString(), leader.DisplayName, "a", "Shared label", "SUPPORTS", false, "First proposition"), new(leader.WideCandidateId.ToString(), leader.DisplayName, "b", "Shared label", "SUPPORTS", false, "Distinct proposition")], null!, 2, 0, 0);
        var comparison = Assert.Single(CompetingOutcomeComparisonProjector.Project([excluded, leader], inventory));
        Assert.Equal(leader.WideCandidateId, comparison.LeaderId);
        Assert.Equal(new[] { "a", "b" }, comparison.Factors.Select(f => f.FactorId));
    }

    [Fact]
    public void Preserves_all_leader_factors_and_children_without_inventing_conflicts()
    {
        var branches = Enumerable.Range(1, 12).Select(i => new WideCandidateBranchScoreDto($"Factor {i}", .8m) { ChildScores = [new($"Proposition {i}", .7m, .9m)] }).ToArray();
        var leader = new WideCandidateDto(Guid.NewGuid(), 1, "Leader", null, .8m, branches) { DecisionContractCode = "A" };
        var competitor = new WideCandidateDto(Guid.NewGuid(), 2, "Competitor", null, .2m, []) { DecisionContractCode = "A" };
        var other = new WideCandidateDto(Guid.NewGuid(), 1, "Other contract", null, .9m, []) { DecisionContractCode = "B" };
        var comparison = Assert.Single(CompetingOutcomeComparisonProjector.Project([leader, competitor, other], null));
        Assert.Equal(leader.WideCandidateId, comparison.LeaderId);
        Assert.Equal(24, comparison.Factors.Count);
        Assert.All(comparison.Factors, f => { Assert.Equal("UNRESOLVED_COMPARISON", f.Status); Assert.Empty(f.Conflicts); Assert.NotEmpty(f.ReviewTask); Assert.Null(f.CandidateScore); });
    }

    [Fact]
    public void Conflicts_remain_recorded_and_unverified_not_inferred_from_scores()
    {
        var leader = new WideCandidateDto(Guid.NewGuid(), 1, "Leader", null, .8m, [new("Negligence", .8m)]);
        var competitor = new WideCandidateDto(Guid.NewGuid(), 2, "Competitor", null, .8m, [new("Negligence", .8m)]);
        var factor = new WideFactorDto("Negligence", "MATTER_DATA", "Disputed allegation", "AVAILABLE", "UNVERIFIED", "Establish duty breach", [], null, "factor", "LEGAL", "MATTER", null, "VALID") { Contradictions = ["Witness A: signal red", "Witness B: signal green"] };
        var inventory = new WideFactorInventoryDto([factor], [new(leader.WideCandidateId.ToString(), leader.DisplayName, "factor", "Negligence", "SUPPORTS", false, "Alleged breach")], null!, 2, 1, 0);
        var row = Assert.Single(Assert.Single(CompetingOutcomeComparisonProjector.Project([leader, competitor], inventory)).Factors);
        Assert.Equal("RECORDED_CONFLICT", row.Status);
        Assert.Equal("UNVERIFIED", row.VerificationStatus);
        Assert.Equal(2, row.Conflicts.Count);
        Assert.Empty(row.CandidateRelationships);
        Assert.Contains("Reconcile", row.ReviewTask);
    }

    [Fact]
    public void Ambiguous_factor_names_do_not_fabricate_identity_or_adverse_relationships()
    {
        var leader = new WideCandidateDto(Guid.NewGuid(), 1, "Leader", null, .8m, [new("Duty", .8m)]);
        var competitor = new WideCandidateDto(Guid.NewGuid(), 2, "Competitor", null, .2m, [new("Duty", .2m)]);
        WideFactorDto Factor(string id) => new("Duty", "MATTER", "Allegation", "AVAILABLE", "UNVERIFIED", "Verify duty", [], null, id, "LEGAL", "MATTER", null, "VALID");
        var inventory = new WideFactorInventoryDto([Factor("a"), Factor("b")], [], null!, 2, 0, 0);
        var row = Assert.Single(Assert.Single(CompetingOutcomeComparisonProjector.Project([leader, competitor], inventory)).Factors);
        Assert.Null(row.FactorId);
        Assert.Null(row.Proposition);
        Assert.Equal("UNRESOLVED_COMPARISON", row.Status);
        Assert.Empty(row.Conflicts);
    }
}
