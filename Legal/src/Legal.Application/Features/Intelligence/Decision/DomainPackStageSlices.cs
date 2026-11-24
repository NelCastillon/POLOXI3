using System.Text.Json;

namespace Legal.Application.Features.Intelligence.Decision;

internal static class DomainPackStageSlices
{
    // Discovery owns dimension coverage and candidate proposal, not source verification. Include source
    // definitions referenced by a retrieved record, a required target, or an applicable concept profile.
    internal static DecisionDomainPackDto ForDiscovery(DecisionDomainPackDto pack, IReadOnlyCollection<DecisionDomainConceptDto> concepts, IEnumerable<string?> documentTypes, string? subtype)
    {
        var codes = documentTypes.OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var profiles = concepts.Select(c => c.VerificationProfileCode).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in pack.VerificationProfiles.Where(p => profiles.Contains(p.ProfileCode)))
            if (profile.EvidenceTypeCode is not null) codes.Add(profile.EvidenceTypeCode);
        var evidence = pack.EvidenceTypes.Where(e => e.IsRequiredCoverage || codes.Contains(e.EvidenceTypeCode)).ToArray();
        codes = evidence.Select(e => e.EvidenceTypeCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return pack with
        {
            EvidenceTypes = evidence,
            VerificationProfiles = pack.VerificationProfiles.Where(p => profiles.Contains(p.ProfileCode) || p.EvidenceTypeCode is not null && codes.Contains(p.EvidenceTypeCode)).ToArray(),
            MatterTypes = pack.MatterTypes.Where(t => string.Equals(t.SubtypeCode, subtype, StringComparison.OrdinalIgnoreCase)).ToArray()
        };
    }

    internal static string ForParents(IEnumerable<string> branchCodes, IReadOnlyList<DecisionDomainConceptDto> concepts, IReadOnlyList<DecisionDomainPackEvidenceTypeDto> evidenceTypes, IReadOnlyList<DecisionDomainConceptRelationDto> relations)
    {
        var assigned = branchCodes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = concepts.Where(c => assigned.Contains("CPT_" + c.ConceptCode)).OrderBy(c => c.ConceptCode, StringComparer.OrdinalIgnoreCase).ToArray();
        var selectedCodes = selected.Select(c => c.ConceptCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return JsonSerializer.Serialize(new
        {
            Concepts = selected.Select(c => new { c.ConceptCode, c.DimensionCode, c.ConceptKindCode, c.SourceClassCode, c.VerificationProfileCode, c.JurisdictionCode, c.VersionNumber }),
            EvidenceRequirements = evidenceTypes.Where(e => assigned.Contains("EVD_" + e.EvidenceTypeCode)).OrderBy(e => e.EvidenceTypeCode, StringComparer.OrdinalIgnoreCase).Select(e => new { e.EvidenceTypeCode, e.DimensionCode, e.IsRequiredCoverage }),
            Dependencies = relations.Where(r => selectedCodes.Contains(r.SourceConceptCode) || selectedCodes.Contains(r.TargetConceptCode)).OrderBy(r => r.SortOrder).ThenBy(r => r.DecisionDomainConceptRelationId).Select(r => new { r.SourceConceptCode, r.TargetConceptCode, r.RelationTypeCode, r.ConstraintCode, r.Description, r.IsHardConstraint })
        });
    }
}
