using System.Reflection;
using System.Text;
using Legal.Api.Controllers;
using Legal.Application.Features.Intelligence;
using Legal.Application.Features.Intelligence.Decision;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class LegalChatEvidenceContextTests
{
    private static readonly MethodInfo AppendGraph = typeof(LegalChatController)
        .GetMethod("AppendEvidenceGraph", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo AppendOutcome = typeof(LegalChatController)
        .GetMethod("AppendDecisionOutcome", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo PickOutcome = typeof(LegalChatController)
        .GetMethod("PickDecisionOutcomeResponse", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo AppendLineage = typeof(LegalChatController)
        .GetMethod("AppendCandidateFactorLineage", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo ContainsRun = typeof(LegalChatController)
        .GetMethod("ContainsRequestedRun", BindingFlags.NonPublic | BindingFlags.Static)!;

    private static WideSearchResponse Response(string answer) => new(Guid.NewGuid(), "Evaluate matter", "DONE", "", 1, 0,
        0m, "UNVERIFIED", answer, [], [], [], 0);

    [Fact]
    public void RequestedRun_MustBelongToSelectedMatter()
    {
        var savedRunId = Guid.NewGuid();
        var unrelatedRunId = Guid.NewGuid();

        Assert.True((bool)ContainsRun.Invoke(null, [new[] { savedRunId }, savedRunId])!);
        Assert.False((bool)ContainsRun.Invoke(null, [new[] { unrelatedRunId }, savedRunId])!);
        Assert.False((bool)ContainsRun.Invoke(null, [Array.Empty<Guid>(), savedRunId])!);
    }

    [Fact]
    public void CandidateLineage_ExcludesRivalSourcesAndDisclosesUnverifiedAuthority()
    {
        WideFactorDto Factor(string id, string name, WideFactorReferenceDto reference) => new(name, "UPLOADED_DOCUMENT", null,
            "AVAILABLE", "UNVERIFIED", "Review", [], null, id, "EVIDENTIARY", "DOCUMENT", null, "VALID")
            { BindingAdmissibility = "REQUIRES_VERIFICATION", References = [reference] };
        var insurance = Factor("f1", "Insurance coverage", new WideFactorReferenceDto("DOCUMENT", "policy.pdf", "p. 1", null, "SUPPLIED"));
        var statute = Factor("f2", "Statutory duty", new WideFactorReferenceDto("LEGAL_AUTHORITY", "California Evidence Code § 669", "Citation proposed", null, "UNVERIFIED"));
        var relation = new WideCandidateFactorRelationDto("c1", "Settlement", "f1", "Insurance coverage", "REQUIRED", true, null);
        var rival = new WideCandidateFactorRelationDto("c2", "Dismissal", "f2", "Statutory duty", "SUPPORTS", false, null);
        var inventory = new WideFactorInventoryDto([insurance, statute], [relation, rival],
            new WideFactorInventorySourceStatusDto(true, 1, true, "PERSONAL_INJURY", "AVAILABLE", "NONE"), 2, 0, 0);
        var builder = new StringBuilder();

        AppendLineage.Invoke(null, [builder, inventory, "Settlement"]);
        Assert.Contains("policy.pdf", builder.ToString());
        Assert.Contains("required proof gap", builder.ToString());
        Assert.DoesNotContain("California Evidence Code", builder.ToString());

        builder.Clear();
        AppendLineage.Invoke(null, [builder, inventory, "Dismissal"]);
        Assert.Contains("related authority (not proof of application): California Evidence Code § 669 | UNVERIFIED", builder.ToString());
        Assert.DoesNotContain("policy.pdf", builder.ToString());
    }

    [Fact]
    public void OverviewOutcome_IsNotReplacedByFirstLandscapeAuthority()
    {
        var authority = "California Evidence Code § 669";
        var resolution = "Confidential negotiated settlement";
        var response = Response(authority) with
        {
            Candidates = [new WideCandidateDto(Guid.NewGuid(), 1, resolution, "Liability and damages remain disputed", 0.62m, [])
                { EvidenceConfidence = 0.3m }],
            CandidateLandscape = new WideCandidateLandscapeDto(null, "COMPETED", null, [], [],
                [new WideCandidateNarrativeDto(null, authority, "AUTHORITATIVE_LEADER", null, "Top statute", [], null, null, null, null, null),
                 new WideCandidateNarrativeDto(null, resolution, "COMPETED_CANDIDATE", null, "Negotiation remains plausible", [], null, null, null, null, null)])
        };
        var builder = new StringBuilder();

        AppendOutcome.Invoke(null, [builder, response]);

        Assert.Contains("Overview decision outcomes", builder.ToString());
        Assert.Contains(resolution, builder.ToString());
        Assert.DoesNotContain("Current decision outcome (leading): " + authority, builder.ToString());
        Assert.DoesNotContain("Overview leading outcome: " + authority, builder.ToString());
        Assert.Contains("statutes and cases below are authorities, NOT outcomes", builder.ToString());
    }

    [Fact]
    public void CitationOnlyResponse_DoesNotDisplaceDecisionCandidateRun()
    {
        var citationRun = Response("citation") with
        {
            CandidateLandscape = new WideCandidateLandscapeDto(null, "INTERPRETIVE", null, [], [],
                [new WideCandidateNarrativeDto(null, "California Evidence Code § 669", "LEADING_INTERPRETATION", null, "Citation", [], null, null, null, null, null)])
        };
        var decisionRun = Response("decision") with
        {
            Candidates = [new WideCandidateDto(Guid.NewGuid(), 1, "Settlement", null, 0.6m, [])]
        };

        var selected = PickOutcome.Invoke(null, [new List<WideSearchResponse> { citationRun, decisionRun }]);

        Assert.Same(decisionRun, selected);
    }

    [Fact]
    public void DocumentRoster_ReportsIntakeWithoutClaimingAtomicProof()
    {
        var versionId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var document = new LegalDocumentDto(documentId, Guid.NewGuid(), "policy.pdf", "application/pdf", "ACTIVE",
            "INSURANCE_POLICY", null, DateTime.UnixEpoch,
            [new LegalDocumentVersionDto(versionId, 1, "hash", "storage", 123, "CLEAN", "EXTRACTED",
                "PDF", null, null, DateTime.UnixEpoch)]);
        var graph = new LegalMatterEvidenceGraphDto(document.MatterId, 1, [], [], []);
        var builder = new StringBuilder();

        AppendGraph.Invoke(null, [builder, graph, new[] { document }, null]);

        Assert.Contains("policy.pdf", builder.ToString());
        Assert.Contains("intake only", builder.ToString());
        Assert.Contains("atomic evidence items: 0", builder.ToString());
        Assert.Contains("malware: CLEAN", builder.ToString());
    }

    [Fact]
    public void IntakeAnchor_IsNotMisreportedAsUnlinkedAtomicEvidence()
    {
        var matterId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        LegalEvidenceGraphItemDto Evidence(string origin, string summary) => new(Guid.NewGuid(), matterId,
            versionId, null, "INSURANCE_POLICY", null, "INSURANCE_COVERAGE", summary, "RECEIVED", null,
            origin, null, null, documentId, "policy.pdf", "INSURANCE_POLICY", 1, null, null, null, null);
        var graph = new LegalMatterEvidenceGraphDto(matterId, 1,
            [Evidence("DOCUMENT_INTAKE", "Intake marker"), Evidence("EXTRACTION", "Coverage assertion")], [], []);
        var builder = new StringBuilder();

        AppendGraph.Invoke(null, [builder, graph, null, null]);

        Assert.Contains("atomic evidence items: 1 | intake anchors: 1", builder.ToString());
        Assert.Contains("Coverage assertion", builder.ToString());
        Assert.DoesNotContain("Intake marker\"", builder.ToString());
    }

    [Fact]
    public void PolicyQuestion_PrioritizesLateAllegedPropositionsAndSourcePassage()
    {
        var matterId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var evidenceId = Guid.NewGuid();
        var policy = new LegalEvidenceGraphItemDto(evidenceId, matterId, versionId, Guid.NewGuid(),
            "INSURANCE_POLICY", null, "INSURANCE_COVERAGE", "Synthetic declarations", "PROPOSED", 0.9m,
            "DYNAMIC_LLM", "INSURANCE_POLICY_COVERAGE", null, Guid.NewGuid(), "policy.pdf",
            "INSURANCE_POLICY", 1, 1, null,
            "SYNTHETIC TEST EVIDENCE. Carrier Pacific Meridian Casualty. Limit $1,000,000 per accident. No coverage determination is implied.", 1m);
        var propositions = Enumerable.Range(0, 50).Select(i => new LegalEvidenceGraphPropositionDto(
            Guid.NewGuid(), matterId, $"Unrelated proposition {i}", "ALLEGED", "DYNAMIC_LLM",
            0.8m, true, []))
            .Append(new LegalEvidenceGraphPropositionDto(Guid.NewGuid(), matterId,
                "The commercial auto policy limit is $1,000,000 per accident.", "ALLEGED", "DYNAMIC_LLM",
                0.9m, false, [new LegalPropositionSupportDto(Guid.NewGuid(), Guid.NewGuid(), evidenceId,
                    "SUPPORTS", "The synthetic declarations state the limit.")]))
            .ToArray();
        var graph = new LegalMatterEvidenceGraphDto(matterId, 1, [policy], propositions, []);
        var builder = new StringBuilder();

        AppendGraph.Invoke(null, [builder, graph, null, "What is the insurance policy limit and coverage?"]);

        var text = builder.ToString();
        Assert.Contains("The commercial auto policy limit is $1,000,000", text);
        Assert.Contains("state: ALLEGED", text);
        Assert.Contains("SYNTHETIC TEST EVIDENCE", text);
        Assert.Contains("No coverage determination is implied", text);
        Assert.Contains("Unrelated proposition 49", text);
        Assert.DoesNotContain("more complete fact proposition(s)", text);
    }

    [Fact]
    public void OversizedProposition_OmitsWholeRecordAndKeepsLaterRelevantPolicyFact()
    {
        var matterId = Guid.NewGuid();
        var evidenceId = Guid.NewGuid();
        var evidence = new LegalEvidenceGraphItemDto(evidenceId, matterId, Guid.NewGuid(), null,
            "INSURANCE_POLICY", null, "INSURANCE_COVERAGE", "Coverage assertion", "PROPOSED", null,
            "DYNAMIC_LLM", null, null, Guid.NewGuid(), "policy.pdf", "INSURANCE_POLICY", 1, 1, null,
            "SYNTHETIC TEST EVIDENCE: limit subject to exclusions.", null);
        var oversized = new LegalEvidenceGraphPropositionDto(Guid.NewGuid(), matterId,
            "UNRELATED_START " + new string('x', 31000) + " UNRELATED_END", "ALLEGED", "DYNAMIC_LLM", null,
            false, []);
        var policy = new LegalEvidenceGraphPropositionDto(Guid.NewGuid(), matterId,
            "The insurance policy is subject to exclusions.", "ALLEGED", "DYNAMIC_LLM", null,
            false, [new LegalPropositionSupportDto(Guid.NewGuid(), Guid.NewGuid(), evidenceId, "SUPPORTS", null)]);
        var graph = new LegalMatterEvidenceGraphDto(matterId, 1, [evidence], [oversized, policy], []);
        var builder = new StringBuilder();

        AppendGraph.Invoke(null, [builder, graph, null, "insurance policy exclusions"]);

        var text = builder.ToString();
        Assert.Contains("The insurance policy is subject to exclusions", text);
        Assert.Contains("state: ALLEGED", text);
        Assert.DoesNotContain("UNRELATED_START", text);
        Assert.DoesNotContain("UNRELATED_END", text);
        Assert.Contains("1 more complete fact proposition(s)", text);
    }
}
