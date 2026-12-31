using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.Finance;

public sealed record FinancialReviewRequest([Required, StringLength(100)] string Area, [Required] Guid EntityId,
    [Required] string Evidence, [Required, StringLength(1000)] string Reason);
public sealed record FinancialDecision([Required] bool? Approve, [Required, StringLength(1000)] string Reason, string? CurrentEvidence, [Required, StringLength(12)] string StatusCode);
public sealed record FinancialFinding(string Area, Guid EntityId, string Evidence, Guid? OpenCaseId);
public sealed record FinancialReview(Guid CaseId, string Area, Guid EntityId, string Evidence, string? CurrentEvidence,
    string StatusCode, string Label, bool CanDecide, string Requester, DateTime CreatedDateUtc, string Reason);
public sealed record FinancialEvent(Guid CaseId, string Area, Guid EntityId, string Label, string Actor, DateTime CreatedDateUtc, string Reason, string Evidence);
public sealed record FinancialReport(List<FinancialFinding> Findings, List<FinancialReview> Cases, List<FinancialEvent> History);

public interface IFinancialIntegrityRepository
{
    Task<FinancialReport> ReadAsync(Guid tenant, Guid actor, CancellationToken ct);
    Task<Guid> SubmitAsync(Guid tenant, Guid actor, FinancialReviewRequest request, CancellationToken ct);
    Task<Guid> DecideAsync(Guid tenant, Guid actor, Guid id, FinancialDecision decision, CancellationToken ct);
}
