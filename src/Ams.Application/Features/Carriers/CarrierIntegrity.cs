using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.Carriers;

public sealed record CarrierReviewRequest(
    [property: Required, StringLength(24)] string Kind,
    [property: Required, StringLength(24)] string EntityType,
    [property: Required] Guid EntityId,
    [property: Required, StringLength(1000)] string Reason);

public sealed record CarrierReviewDecision([property: Required] bool? Approve, [property: Required, StringLength(1000)] string Reason);

public sealed class CarrierFinding
{
    public string Kind { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public Guid EntityId { get; set; }
    public Guid? CarrierId { get; set; }
    public string Reference { get; set; } = string.Empty;
    public string Evidence { get; set; } = string.Empty;
    public Guid? TargetCarrierId { get; set; }
    public string? TargetName { get; set; }
    public Guid? PendingId { get; set; }
}

public sealed class CarrierCase
{
    public Guid CaseId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public Guid EntityId { get; set; }
    public string Evidence { get; set; } = string.Empty;
    public Guid? TargetCarrierId { get; set; }
    public string Status { get; set; } = string.Empty;
    public bool Pending { get; set; }
    public bool CanDecide { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedDateUtc { get; set; }
    public string Requester { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string? Reviewer { get; set; }
    public Guid? ModifiedByUserId { get; set; }
    public DateTime? ModifiedDateUtc { get; set; }
    public string? DecisionReason { get; set; }
}

public sealed record CarrierIntegrityReport(IReadOnlyList<CarrierFinding> Findings, IReadOnlyList<CarrierCase> Cases);

public interface ICarrierIntegrityRepository
{
    Task<CarrierIntegrityReport> ReadAsync(Guid tenant, Guid actor, CancellationToken ct);
    Task<Guid> SubmitAsync(Guid tenant, Guid actor, CarrierReviewRequest request, CancellationToken ct);
    Task DecideAsync(Guid tenant, Guid actor, Guid caseId, CarrierReviewDecision decision, CancellationToken ct);
}
