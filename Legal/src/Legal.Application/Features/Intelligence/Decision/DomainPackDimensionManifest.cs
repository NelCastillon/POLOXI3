namespace Legal.Application.Features.Intelligence.Decision;

// L3 assignment coverage, not a measure of evidence verification or legal sufficiency.
public sealed record DomainPackDimensionManifest(string DimensionCode, string Status, int Processed, int Deferred, int Excluded, int Incomplete, int NotAssessed);

internal static class DomainPackManifestBuilder
{
    internal static IReadOnlyList<DomainPackDimensionManifest> Build(IEnumerable<string> dimensions, IEnumerable<(string Dimension, string Branch)> targets, IReadOnlyDictionary<string,string> results)
    {
        var byDimension = targets.ToLookup(t => t.Dimension, t => t.Branch, StringComparer.OrdinalIgnoreCase);
        return dimensions.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Select(d =>
        {
            int processed = 0, deferred = 0, excluded = 0, incomplete = 0, notAssessed = 0;
            foreach (var target in byDimension[d].Distinct(StringComparer.OrdinalIgnoreCase))
            {
                switch (results.GetValueOrDefault(target))
                {
                    case WideProcessingResults.PropositionsGenerated or WideProcessingResults.InformationGap or WideProcessingResults.NotApplicable: processed++; break;
                    case WideProcessingResults.DeferredAcquisition: deferred++; break;
                    case WideScopeStatuses.ExcludedByRule or WideScopeStatuses.ExcludedDeterministic: excluded++; break;
                    case WideProcessingResults.Failed or WideProcessingResults.ThinResult: incomplete++; break;
                    default: notAssessed++; break;
                }
            }
            var status = incomplete > 0 ? "INCOMPLETE" : notAssessed + deferred + excluded == 0 && processed > 0 ? "PROCESSED" : processed > 0 ? "PARTIAL" : notAssessed > 0 ? "NOT_ASSESSED" : deferred > 0 ? "DEFERRED" : excluded > 0 ? "EXCLUDED" : "NOT_ASSESSED";
            return new DomainPackDimensionManifest(d, status, processed, deferred, excluded, incomplete, notAssessed);
        }).ToArray();
    }
}
