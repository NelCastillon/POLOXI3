using Legal.Application.Features.Intelligence;
using Legal.Application.Features.Intelligence.Decision;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class DecisionBriefProjectionTests
{
    [Fact]
    public void Projection_preserves_candidate_analysis_and_identifies_run_level_sources()
    {
        var version = Guid.NewGuid();
        var analysis = new WideCandidateFullAnalysisNarrativeDto(
            "Settlement is disputed.", null, "The release states a different amount.", null,
            "The insurer denies accepting the offer.", "The agreement is unsigned.", null, null, null, null, null);
        var candidate = new WideCandidateNarrativeDto(null, "Settlement", "COMPETED_CANDIDATE", null,
            "Overview", [], null, null, null, null, analysis);
        var evidence = new PoloxiEvidenceDto(Guid.NewGuid(), Guid.NewGuid(), "DOCUMENT", Guid.NewGuid(),
            "LEGAL_MATTER", "Release", "The proposed amount is $10,000.", null, 1m, 1, ["Settlement"])
            { LegalDocumentFileName = "release.pdf", LegalDocumentVersionId = version };
        var authority = new WideExternalKnowledgeSnippet("duty", "Example statute § 10", "https://example.test/statute",
            "A supplied statutory passage.", 0.8m, DateTime.UnixEpoch)
            { AuthorityKind = "Statute", AuthorityIdentityVerified = false, PropositionSupportStatus = "UNVERIFIED", Jurisdiction = "Example" };

        var brief = DecisionBriefProjector.Project(candidate, [evidence], [authority], []);

        Assert.Contains(brief.Sections, s => s.Title == "Contrary case" && s.Text.Contains("denies"));
        Assert.Contains(brief.Sections, s => s.Title == "Evidence and legal authority" && s.Text.Contains("different amount"));
        var source = Assert.Single(brief.Evidence);
        Assert.Equal(version, source.DocumentVersionId);
        Assert.Equal("release.pdf", source.Title);
        Assert.Contains("$10,000", source.Passage);
        Assert.Contains("does not establish authentication or candidate-specific support", source.Provenance);
        var statute = Assert.Single(brief.Authorities);
        Assert.Equal("Example statute § 10", statute.Title);
        Assert.Equal("https://example.test/statute", statute.Reference);
        Assert.Contains("identity not verified", statute.Provenance);
        Assert.Contains("UNVERIFIED", statute.Provenance);
        Assert.Contains("applicability and current treatment require review", statute.Provenance);
    }

    [Fact]
    public void Projection_handles_missing_analysis_and_keeps_research_leads_distinct()
    {
        var lead = new WideProposedAuthorityDto("Example case", "Case", "Potentially relevant", "UNVERIFIED")
            { Url = "javascript:alert(1)" };
        var brief = DecisionBriefProjector.Project(null, [], [], [lead]);

        Assert.Empty(brief.Sections);
        Assert.Empty(brief.Evidence);
        var authority = Assert.Single(brief.Authorities);
        Assert.Null(authority.Reference);
        Assert.Contains("research lead", authority.Provenance);
        Assert.Contains("not evidence of applicability or support", authority.Provenance);
    }

    [Fact]
    public void Projection_uses_only_the_selected_candidate_and_falls_back_to_saved_overview()
    {
        var selected = new WideCandidateNarrativeDto(null, "Selected", "COMPETED_CANDIDATE", null,
            "Selected candidate's analysis", [], null, null, null, null, null);
        var brief = DecisionBriefProjector.Project(selected, [], [], []);

        Assert.Equal("Selected candidate's analysis", Assert.Single(brief.Sections).Text);
    }
}
