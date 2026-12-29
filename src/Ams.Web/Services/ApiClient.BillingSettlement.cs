using System.Net.Http.Json;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Billing;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    public async Task<AgencyBillWorkspaceDto> GetAgencyBillWorkspaceAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.GetAsync($"api/billing/agency-bill/workspace?tenantId={tenantId}", cancellationToken);
        await EnsureSuccessWithDetailsAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<AgencyBillWorkspaceDto>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("Billing workspace response was empty.");
    }

    public Task<AgencyBillSynchronizationResultDto> SynchronizeAgencyBillAsync(SynchronizeAgencyBillRequest request, CancellationToken cancellationToken = default)
        => PostBillingAsync<SynchronizeAgencyBillRequest, AgencyBillSynchronizationResultDto>("synchronize", request, cancellationToken);

    public Task<IReadOnlyList<AgencyBillInstallmentDto>> CreateAgencyBillScheduleAsync(CreateAgencyBillInstallmentScheduleRequest request, CancellationToken cancellationToken = default)
        => PostBillingAsync<CreateAgencyBillInstallmentScheduleRequest, IReadOnlyList<AgencyBillInstallmentDto>>("installment-schedules", request, cancellationToken);

    public Task<Guid> AllocateAgencyBillPaymentAsync(AllocateAgencyBillPaymentRequest request, CancellationToken cancellationToken = default)
        => PostBillingAsync<AllocateAgencyBillPaymentRequest, Guid>("allocations", request, cancellationToken);

    public Task<Guid> ReverseAgencyBillAllocationAsync(ReverseAgencyBillPaymentAllocationRequest request, CancellationToken cancellationToken = default)
        => PostBillingAsync<ReverseAgencyBillPaymentAllocationRequest, Guid>("allocations/reverse", request, cancellationToken);

    public Task<AgencyBillDelinquencyRunResultDto> RunAgencyBillDelinquencyAsync(RunAgencyBillDelinquencyRequest request, CancellationToken cancellationToken = default)
        => PostBillingAsync<RunAgencyBillDelinquencyRequest, AgencyBillDelinquencyRunResultDto>("delinquency/run", request, cancellationToken);

    public Task<Guid> CreateAgencyBillLateNoticeAsync(CreateAgencyBillLateNoticeRequest request, CancellationToken cancellationToken = default)
        => PostBillingAsync<CreateAgencyBillLateNoticeRequest, Guid>("late-notices", request, cancellationToken);

    public Task<Guid> CreateAgencyBillReferralAsync(CreateNonPaymentReferralRequest request, CancellationToken cancellationToken = default)
        => PostBillingAsync<CreateNonPaymentReferralRequest, Guid>("nonpayment-referrals", request, cancellationToken);

    public Task ReviewAgencyBillReferralAsync(ReviewNonPaymentReferralRequest request, CancellationToken cancellationToken = default)
        => PostBillingCommandAsync("nonpayment-referrals/review", request, cancellationToken);

    public Task<Guid> UpsertAgencyBillFinanceCompanyAsync(UpsertFinanceCompanyRequest request, CancellationToken cancellationToken = default)
        => PostBillingAsync<UpsertFinanceCompanyRequest, Guid>("finance-companies", request, cancellationToken);

    public Task<Guid> CreateAgencyBillFinanceAgreementAsync(CreateFinanceAgreementRequest request, CancellationToken cancellationToken = default)
        => PostBillingAsync<CreateFinanceAgreementRequest, Guid>("finance-agreements", request, cancellationToken);

    public Task UpdateAgencyBillFundingAsync(UpdateFinanceAgreementFundingRequest request, CancellationToken cancellationToken = default)
        => PostBillingCommandAsync("finance-agreements/funding", request, cancellationToken);

    public Task<Guid> CreateAgencyBillReconciliationAsync(CreateAgencyBillReconciliationRequest request, CancellationToken cancellationToken = default)
        => PostBillingAsync<CreateAgencyBillReconciliationRequest, Guid>("reconciliations", request, cancellationToken);

    public Task<Guid> AddAgencyBillReconciliationLineAsync(AddAgencyBillReconciliationLineRequest request, CancellationToken cancellationToken = default)
        => PostBillingAsync<AddAgencyBillReconciliationLineRequest, Guid>("reconciliations/lines", request, cancellationToken);

    public Task UpdateAgencyBillReconciliationLineAsync(UpdateAgencyBillReconciliationLineRequest request, CancellationToken cancellationToken = default)
        => PostBillingCommandAsync("reconciliations/lines/update", request, cancellationToken);

    public Task CompleteAgencyBillReconciliationAsync(CompleteAgencyBillReconciliationRequest request, CancellationToken cancellationToken = default)
        => PostBillingCommandAsync("reconciliations/complete", request, cancellationToken);

    private async Task PostBillingCommandAsync<TRequest>(string path, TRequest request, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.PostAsJsonAsync($"api/billing/agency-bill/{path}", request, cancellationToken);
        await EnsureSuccessWithDetailsAsync(response, cancellationToken);
    }

    private async Task<TResponse> PostBillingAsync<TRequest, TResponse>(string path, TRequest request, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.PostAsJsonAsync($"api/billing/agency-bill/{path}", request, cancellationToken);
        await EnsureSuccessWithDetailsAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<TResponse>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("Billing operation response was empty.");
    }
}
