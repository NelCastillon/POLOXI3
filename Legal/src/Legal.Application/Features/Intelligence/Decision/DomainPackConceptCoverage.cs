namespace Legal.Application.Features.Intelligence.Decision;

public sealed record DomainPackConceptCoverage(string PackCode, int DimensionCount, int ConfiguredConceptCount, IReadOnlyList<DomainPackConceptCoverageGap> Gaps);

public sealed record DomainPackConceptCoverageGap(string DimensionCode, string DimensionName, int ConfiguredEvidenceTypeCount);

public static class DomainPackConceptCoverageEvaluator
{
    public static DomainPackConceptCoverage Evaluate(DecisionDomainPackDto pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        var concepts = pack.Concepts
            .Where(concept => !string.IsNullOrWhiteSpace(concept.DimensionCode))
            .Select(concept => concept.DimensionCode.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var gaps = pack.Dimensions
            .Where(dimension => !string.IsNullOrWhiteSpace(dimension.DimensionCode) && !concepts.Contains(dimension.DimensionCode.Trim()))
            .Select(dimension => new DomainPackConceptCoverageGap(
                dimension.DimensionCode,
                dimension.Name,
                pack.EvidenceTypes.Count(evidence => string.Equals(evidence.DimensionCode?.Trim(), dimension.DimensionCode.Trim(), StringComparison.OrdinalIgnoreCase))))
            .ToArray();
        return new(pack.PackCode, pack.Dimensions.Count, pack.Concepts.Count, gaps);
    }
}
