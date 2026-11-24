using System.ComponentModel.DataAnnotations;

namespace Legal.Application.Features.Intelligence.Decision.Media;

public sealed record MediaTimelineEntry(Guid LinkId, Guid PropositionId, Guid AnchorId, Guid VersionId, string PropositionText, string ReviewStatus, string EvidenceKind, long? StartMs, long? EndMs, string? SpeakerLabel, string? TranscriptSegmentRef, byte[] RowVersion);
public sealed record MediaTimelineReviewRequest(string Status, byte[] RowVersion) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (string.IsNullOrWhiteSpace(Status)) yield return new("Select a review status.");
        if (RowVersion is null || RowVersion.Length != 8) yield return new("Refresh the timeline before reviewing.");
    }
}
