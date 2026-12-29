using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Billing;
using System.ComponentModel.DataAnnotations;
using System.Reflection;

namespace Ams.Application.Services;

public sealed class AgencyBillService(IAgencyBillRepository repository) : IAgencyBillService
{
    public Task<AgencyBillWorkspaceDto> GetWorkspaceAsync(Guid tenantId, CancellationToken cancellationToken = default)
        => Validated(tenantId, null, () => repository.GetWorkspaceAsync(tenantId, cancellationToken));

    public Task<AgencyBillSynchronizationResultDto> SynchronizeAsync(SynchronizeAgencyBillRequest request, CancellationToken cancellationToken = default)
        => Validated(request.TenantId, request, () =>
        {
            if (request.FromDate > request.ThroughDate) throw new ValidationException("From date must not follow through date.");
            return repository.SynchronizeAsync(request, cancellationToken);
        });

    public Task<IReadOnlyList<AgencyBillInstallmentDto>> CreateInstallmentScheduleAsync(CreateAgencyBillInstallmentScheduleRequest request, CancellationToken cancellationToken = default)
        => Validated(request.TenantId, request, () => repository.CreateInstallmentScheduleAsync(request, cancellationToken));

    public Task<Guid> AllocatePaymentAsync(AllocateAgencyBillPaymentRequest request, CancellationToken cancellationToken = default)
        => Validated(request.TenantId, request, () =>
        {
            if (request.IdempotencyKey is null || request.IdempotencyKey == Guid.Empty) throw new ValidationException("A nonempty idempotency key is required for payment allocation.");
            return repository.AllocatePaymentAsync(request, cancellationToken);
        });

    public Task<Guid> ReverseAllocationAsync(ReverseAgencyBillPaymentAllocationRequest request, CancellationToken cancellationToken = default)
        => Validated(request.TenantId, request, () => repository.ReverseAllocationAsync(request, cancellationToken));

    public Task<AgencyBillDelinquencyRunResultDto> RunDelinquencyAsync(RunAgencyBillDelinquencyRequest request, CancellationToken cancellationToken = default)
        => Validated(request.TenantId, request, () => repository.RunDelinquencyAsync(request, cancellationToken));

    public Task<Guid> CreateLateNoticeAsync(CreateAgencyBillLateNoticeRequest request, CancellationToken cancellationToken = default)
        => Validated(request.TenantId, request, () => repository.CreateLateNoticeAsync(request, cancellationToken));

    public Task<Guid> CreateNonPaymentReferralAsync(CreateNonPaymentReferralRequest request, CancellationToken cancellationToken = default)
        => Validated(request.TenantId, request, () => repository.CreateNonPaymentReferralAsync(request, cancellationToken));

    public Task ReviewNonPaymentReferralAsync(ReviewNonPaymentReferralRequest request, CancellationToken cancellationToken = default)
        => Validated(request.TenantId, request, () => repository.ReviewNonPaymentReferralAsync(request, cancellationToken));

    public Task<Guid> CreateReconciliationAsync(CreateAgencyBillReconciliationRequest request, CancellationToken cancellationToken = default)
        => Validated(request.TenantId, request, () =>
        {
            if (request.PeriodStartDate > request.PeriodEndDate) throw new ValidationException("Statement period start must not follow its end.");
            return repository.CreateReconciliationAsync(request, cancellationToken);
        });

    public Task<Guid> AddReconciliationLineAsync(AddAgencyBillReconciliationLineRequest request, CancellationToken cancellationToken = default)
        => Validated(request.TenantId, request, () =>
        {
            if (request.AgencyBillReceivableId is null && request.PaymentAllocationId is null) throw new ValidationException("Select a receivable or payment allocation to reconcile.");
            return repository.AddReconciliationLineAsync(request, cancellationToken);
        });

    public Task UpdateReconciliationLineAsync(UpdateAgencyBillReconciliationLineRequest request, CancellationToken cancellationToken = default)
        => Validated(request.TenantId, request, () => repository.UpdateReconciliationLineAsync(request, cancellationToken));

    public Task CompleteReconciliationAsync(CompleteAgencyBillReconciliationRequest request, CancellationToken cancellationToken = default)
        => Validated(request.TenantId, request, () => repository.CompleteReconciliationAsync(request, cancellationToken));

    public Task<Guid> UpsertFinanceCompanyAsync(UpsertFinanceCompanyRequest request, CancellationToken cancellationToken = default)
        => Validated(request.TenantId, request, () => repository.UpsertFinanceCompanyAsync(request, cancellationToken));

    public Task<Guid> CreateFinanceAgreementAsync(CreateFinanceAgreementRequest request, CancellationToken cancellationToken = default)
        => Validated(request.TenantId, request, () => repository.CreateFinanceAgreementAsync(request, cancellationToken));

    public Task UpdateFinanceAgreementFundingAsync(UpdateFinanceAgreementFundingRequest request, CancellationToken cancellationToken = default)
        => Validated(request.TenantId, request, () => repository.UpdateFinanceAgreementFundingAsync(request, cancellationToken));

    private static void Validate(Guid tenantId, object? request)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        if (request is null) return;
        Validator.ValidateObject(request, new ValidationContext(request), validateAllProperties: true);
        var parameters = request.GetType().GetConstructors().OrderByDescending(x => x.GetParameters().Length).FirstOrDefault()?.GetParameters()
            .ToDictionary(x => x.Name!, StringComparer.OrdinalIgnoreCase);
        foreach (var property in request.GetType().GetProperties())
        {
            var value = property.GetValue(request);
            if (parameters is not null && parameters.TryGetValue(property.Name, out var parameter))
                Validator.ValidateValue(value, new ValidationContext(request) { MemberName = property.Name }, parameter.GetCustomAttributes<ValidationAttribute>());
            if (value is Guid id && id == Guid.Empty) throw new ValidationException($"{property.Name} must not be empty.");
            if (value is DateOnly date && date == default) throw new ValidationException($"{property.Name} is required.");
            if (value is decimal amount && decimal.Round(amount, 2) != amount) throw new ValidationException($"{property.Name} must have at most two decimal places.");
            if (value is decimal money && (money > 9999999999999999.99m || money < -9999999999999999.99m)) throw new ValidationException($"{property.Name} exceeds the supported database amount.");
        }
    }

    private static Task<T> Validated<T>(Guid tenantId, object? request, Func<Task<T>> action)
    {
        Validate(tenantId, request);
        return action();
    }

    private static Task Validated(Guid tenantId, object request, Func<Task> action)
    {
        Validate(tenantId, request);
        return action();
    }
}
