using System.Collections;
using System.Reflection;
using Legal.Application.Features.Intelligence;
using Legal.Application.Features.Intelligence.Decision;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class NextInformationSelectionDetailTests
{
    private static ResolutionRequirement Requirement(Guid id, decimal adv) => new(id, "Brake condition", [], "Establish brake condition", "Obtain the inspection findings", "ALLEGED", "UNVERIFIED", [], [], .8m, .5m, adv);
    private static WideFactorDto Factor(string id) => new("Factor " + id, "MATTER", "Supplied value " + id, "AVAILABLE", "UNVERIFIED", "Verify requirement " + id, [], null, id, "FACTUAL", "MATTER", null, "VALID");

    [Fact]
    public void Every_unresolved_factor_is_retained_without_inventing_information_value()
    {
        var original = Requirement(Guid.NewGuid(), .8m);
        var factors = Enumerable.Range(1, 18).Select(i => Factor(i.ToString())).ToArray();
        var inventory = new WideFactorInventoryDto(factors, [], null!, 0, 0, 0);
        var requirements = NextInformationRequirements.Merge([original], [], inventory);
        Assert.Equal(19, requirements.Count);
        Assert.Equal(original, requirements[0]);
        Assert.All(requirements.Skip(1), r => { Assert.Equal("SAVED_FACTOR_REVIEW", r.PriorityBasis); Assert.Equal(0m, r.LegalAdv); Assert.Contains(r.CurrentValue!, r.MissingInformation); Assert.Contains("validated relationship", r.MissingInformation); });
    }

    [Fact]
    public void Exact_identity_merge_preserves_adv_conflicts_sources_and_validated_candidate_effects()
    {
        var id = Guid.NewGuid();
        var leader = new WideCandidateDto(Guid.NewGuid(), 1, "Granted in part", null, .75m, []);
        var factor = Factor(id.ToString()) with { Contradictions = ["Witness A: red", "Witness B: green"], References = [new("DOCUMENT", "Witness statement", "page 5", null, "UNVERIFIED") { Excerpt = "I saw the red signal." }] };
        var inventory = new WideFactorInventoryDto([factor], [new(leader.WideCandidateId.ToString(), leader.DisplayName, factor.FactorId, factor.FactorName, "CONDITIONAL", false, "Allocation requires resolution")], null!, 1, 0, 0);
        var result = Assert.Single(NextInformationRequirements.Merge([Requirement(id, .7m)], [leader], inventory));
        Assert.Equal(.7m, result.LegalAdv);
        Assert.Equal("INFORMATION_VALUE", result.PriorityBasis);
        Assert.Equal(2, result.ContradictingEvidence.Count);
        Assert.Equal("I saw the red signal.", Assert.Single(result.Sources).Excerpt);
        Assert.Contains("Allocation requires resolution", Assert.Single(result.CandidateEffects));
        Assert.Contains("Reconcile each recorded conflicting account", result.MissingInformation);
    }

    [Fact]
    public void Resolved_admitted_factor_is_not_added_as_an_unresolved_task()
    {
        var candidate = new WideCandidateDto(Guid.NewGuid(), 1, "Outcome", null, .8m, []);
        var factor = Factor("resolved") with { CountsTowardEvidenceScore = true, VerificationStatus = "VERIFIED", EvidenceAdmissionState = "VERIFIED", BindingAdmissibility = "ADMITTED" };
        var inventory = new WideFactorInventoryDto([factor], [new(candidate.WideCandidateId.ToString(), candidate.DisplayName, factor.FactorId, factor.FactorName, "SUPPORTS", false, "Verified proposition")], null!, 1, 0, 0);
        Assert.Empty(NextInformationRequirements.Merge([], [candidate], inventory));
    }

    [Fact]
    public void Partial_proposals_are_completed_by_specific_traceable_fallback_actions()
    {
        var first = Requirement(Guid.NewGuid(), .9m);
        var second = Requirement(Guid.NewGuid(), .6m) with { ContradictingEvidence = ["Inspection A: defect", "Inspection B: no defect"] };
        var type = typeof(NextBestActionService).GetNestedType("ActionProposal", BindingFlags.NonPublic)!;
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type))!;
        var proposal = Activator.CreateInstance(type, [first.PropositionId.ToString(), "Obtain the brake inspection report", "Certified inspection findings for the collision vehicle", null])!;
        list.Add(proposal);
        var method = typeof(NextBestActionService).GetMethod("SelectEligibleActions", BindingFlags.NonPublic | BindingFlags.Static)!;
        var actions = (IReadOnlyList<NextBestAction>)method.Invoke(null, [list, new[] { first, second }])!;
        Assert.Equal(2, actions.Count);
        Assert.Equal(first.PropositionId, actions[0].PropositionId);
        Assert.Equal("Obtain the brake inspection report", actions[0].Title);
        Assert.Contains("Inspection B: no defect", actions[1].InformationSought);
        Assert.Contains("exact passage", actions[1].InformationSought);
        Assert.Equal(second, actions[1].Basis);
    }
}
