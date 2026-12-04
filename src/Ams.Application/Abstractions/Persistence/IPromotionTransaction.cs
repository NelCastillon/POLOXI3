namespace Ams.Application.Abstractions.Persistence;

public interface IPromotionTransaction
{
    Task<T> ExecuteAsync<T>(Guid tenantId, Guid intakeSessionId, Func<Task<T>> action, CancellationToken cancellationToken);
}
