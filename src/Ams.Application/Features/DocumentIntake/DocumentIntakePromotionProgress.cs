namespace Ams.Application.Features.DocumentIntake;

public sealed record DocumentIntakePromotionProgressDto(
    string? CorrelationId, int CurrentStage, string StatusCode, string? Message,
    Guid? TargetEntityId, DateTime? UpdatedDateUtc, IReadOnlyList<string> Stages);

public interface ISubmissionPromotionProgress
{
    Task ReportAsync(int stage, CancellationToken cancellationToken);
}
