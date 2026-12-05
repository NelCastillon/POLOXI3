using Ams.Application.Features.SubmissionIntake;

namespace Ams.Application.Common.Dtos;

public sealed class SubmissionCoverageRequirementDto : SubmissionCoverageValues
{
    public string? CoverageCode { get; set; }
    public string? CoverageName { get; set; }
    public Guid CoverageRequirementId { get; set; }
    public Guid TenantId { get; set; }
    public Guid SubmissionLineId { get; set; }
    public DateTime CreatedDateUtc { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public DateTime? ModifiedDateUtc { get; set; }
    public Guid? ModifiedByUserId { get; set; }
    public bool IsDeleted { get; set; }
}
