namespace Legal.Application.Features.Intelligence.Decision;

public sealed record DecisionBriefSection(string Title, string Text);

public sealed record DecisionBriefSource(string Title, string? Passage, string Provenance, string? Reference, Guid? DocumentVersionId = null);

public sealed record DecisionBriefProjection(
    IReadOnlyList<DecisionBriefSection> Sections,
    IReadOnlyList<DecisionBriefSource> Evidence,
    IReadOnlyList<DecisionBriefSource> Authorities);

public static class DecisionBriefProjector
{
    public static DecisionBriefProjection Project(
        WideCandidateNarrativeDto? candidate,
        IReadOnlyCollection<PoloxiEvidenceDto> evidence,
        IReadOnlyCollection<WideExternalKnowledgeSnippet> retrievedSources,
        IReadOnlyCollection<WideProposedAuthorityDto> proposedAuthorities)
    {
        var sections = new List<DecisionBriefSection>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string title, string? text)
        {
            if (!string.IsNullOrWhiteSpace(text) && seen.Add(text.Trim()))
                sections.Add(new DecisionBriefSection(title, text.Trim()));
        }

        var analysis = candidate?.FullAnalysis;
        if (analysis is not null)
        {
            Add("Executive assessment", analysis.ExecutiveAssessment);
            Add("Evidence and legal authority", analysis.EvidenceAndAuthorityPosition);
            Add("Case analysis", analysis.WhyCurrentPosition);
            Add("Comparison with the strongest alternative", analysis.ComparisonWithStrongestAlternative);
            Add("Contrary case", analysis.StrongestCaseAgainst);
            Add("Material uncertainty", analysis.MaterialUncertainty);
            Add("What strengthens this outcome", analysis.WhatStrengthensCandidate);
            Add("What weakens this outcome", analysis.WhatWeakensCandidate);
            Add("What could change the assessment", analysis.WhatCouldChangePosition);
            Add("Next information to obtain", analysis.NextBestInformation);
            Add("Current decision position", analysis.CurrentDecisionPosition);
        }
        if (sections.Count == 0)
            Add("Candidate assessment", candidate?.OverviewNarrative);

        var evidenceSources = evidence
            .Where(item => !string.IsNullOrWhiteSpace(item.Title) || !string.IsNullOrWhiteSpace(item.Excerpt))
            .Select(item => new DecisionBriefSource(
                string.IsNullOrWhiteSpace(item.LegalDocumentFileName) ? item.Title : item.LegalDocumentFileName,
                item.Excerpt,
                $"Admitted run item · {item.ModuleCode} · {item.EntityTypeCode}{(item.LegalDocumentVersionId is { } version ? $" · document version: {version}" : "")}; admission does not establish authentication or candidate-specific support",
                null, item.LegalDocumentVersionId))
            .ToList();
        var authoritySources = new List<DecisionBriefSource>();
        foreach (var source in retrievedSources)
        {
            if (string.IsNullOrWhiteSpace(source.Title) && string.IsNullOrWhiteSpace(source.Snippet))
                continue;

            var isAuthority = !string.IsNullOrWhiteSpace(source.AuthorityKind);
            var title = isAuthority || string.IsNullOrWhiteSpace(source.LegalDocumentFileName) ? source.Title : source.LegalDocumentFileName;
            var provenance = isAuthority
                ? $"{source.AuthorityKind} · identity {(source.AuthorityIdentityVerified ? "verified" : "not verified")} · reported proposition support: {(string.IsNullOrWhiteSpace(source.PropositionSupportStatus) ? "not supplied" : source.PropositionSupportStatus)}; applicability and current treatment require review"
                : "Retrieved run source; authentication and candidate-specific support require review";
            if (!string.IsNullOrWhiteSpace(source.Jurisdiction))
                provenance += $" · jurisdiction: {source.Jurisdiction}";
            if (!string.IsNullOrWhiteSpace(source.BranchDisplayName))
                provenance += $" · retrieved for: {source.BranchDisplayName}";
            if (!string.IsNullOrWhiteSpace(source.SourceProvider))
                provenance += $" · provider: {source.SourceProvider}";
            if (!string.IsNullOrWhiteSpace(source.SourceVersion))
                provenance += $" · source version: {source.SourceVersion}";
            if (source.LegalDocumentVersionId is { } documentVersion)
                provenance += $" · document version: {documentVersion}";

            var reference = Uri.TryCreate(source.Url, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                ? source.Url : null;
            var entry = new DecisionBriefSource(title ?? "", source.Snippet, provenance, reference, source.LegalDocumentVersionId);
            if (isAuthority) authoritySources.Add(entry);
            else evidenceSources.Add(entry);
        }

        foreach (var authority in proposedAuthorities)
        {
            var reference = Uri.TryCreate(authority.Url, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                ? authority.Url : null;
            authoritySources.Add(new DecisionBriefSource(authority.Name, authority.Relevance,
                $"Proposed {authority.Kind} research lead · identity status: {authority.VerificationStatus}; proposed relevance is not evidence of applicability or support", reference));
        }

        return new DecisionBriefProjection(sections, evidenceSources, authoritySources);
    }
}
