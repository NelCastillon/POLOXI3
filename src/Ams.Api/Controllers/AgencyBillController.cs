using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Billing;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/billing/agency-bill")]
public sealed class AgencyBillController(IAgencyBillService service) : ControllerBase
{
    [HttpGet("workspace")]
    public async Task<IActionResult> GetWorkspace([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => AuthenticatedRequestContext.CanViewBilling(User, tenantId)
            ? Ok(await service.GetWorkspaceAsync(tenantId, cancellationToken)) : Forbid();

    [HttpPost("synchronize")]
    public Task<IActionResult> Synchronize(SynchronizeAgencyBillRequest request, CancellationToken cancellationToken)
        => MutateAsync(request.TenantId, async () => Ok(await service.SynchronizeAsync(request with { UserId = Actor }, cancellationToken)));

    [HttpPost("installment-schedules")]
    public Task<IActionResult> CreateSchedule(CreateAgencyBillInstallmentScheduleRequest request, CancellationToken cancellationToken)
        => MutateAsync(request.TenantId, async () => Ok(await service.CreateInstallmentScheduleAsync(request with { UserId = Actor }, cancellationToken)));

    [HttpPost("allocations")]
    public Task<IActionResult> Allocate(AllocateAgencyBillPaymentRequest request, CancellationToken cancellationToken)
        => MutateAsync(request.TenantId, async () => Ok(await service.AllocatePaymentAsync(request with { UserId = Actor }, cancellationToken)));

    [HttpPost("allocations/reverse")]
    public Task<IActionResult> Reverse(ReverseAgencyBillPaymentAllocationRequest request, CancellationToken cancellationToken)
        => MutateAsync(request.TenantId, async () => Ok(await service.ReverseAllocationAsync(request with { UserId = Actor }, cancellationToken)));

    [HttpPost("delinquency/run")]
    public Task<IActionResult> RunDelinquency(RunAgencyBillDelinquencyRequest request, CancellationToken cancellationToken)
        => MutateAsync(request.TenantId, async () => Ok(await service.RunDelinquencyAsync(request with { UserId = Actor }, cancellationToken)));

    [HttpPost("late-notices")]
    public Task<IActionResult> CreateLateNotice(CreateAgencyBillLateNoticeRequest request, CancellationToken cancellationToken)
        => MutateAsync(request.TenantId, async () => Ok(await service.CreateLateNoticeAsync(request with { UserId = Actor }, cancellationToken)));

    [HttpPost("nonpayment-referrals")]
    public Task<IActionResult> CreateReferral(CreateNonPaymentReferralRequest request, CancellationToken cancellationToken)
        => MutateAsync(request.TenantId, async () => Ok(await service.CreateNonPaymentReferralAsync(request with { UserId = Actor }, cancellationToken)));

    [HttpPost("nonpayment-referrals/review")]
    public Task<IActionResult> ReviewReferral(ReviewNonPaymentReferralRequest request, CancellationToken cancellationToken)
        => MutateAsync(request.TenantId, async () =>
        {
            await service.ReviewNonPaymentReferralAsync(request with { UserId = Actor }, cancellationToken);
            return NoContent();
        });

    [HttpPost("reconciliations")]
    public Task<IActionResult> CreateReconciliation(CreateAgencyBillReconciliationRequest request, CancellationToken cancellationToken)
        => MutateAsync(request.TenantId, async () => Ok(await service.CreateReconciliationAsync(request with { UserId = Actor }, cancellationToken)));

    [HttpPost("reconciliations/lines")]
    public Task<IActionResult> AddReconciliationLine(AddAgencyBillReconciliationLineRequest request, CancellationToken cancellationToken)
        => MutateAsync(request.TenantId, async () => Ok(await service.AddReconciliationLineAsync(request with { UserId = Actor }, cancellationToken)));

    [HttpPost("reconciliations/lines/update")]
    public Task<IActionResult> UpdateReconciliationLine(UpdateAgencyBillReconciliationLineRequest request, CancellationToken cancellationToken)
        => MutateAsync(request.TenantId, async () =>
        {
            await service.UpdateReconciliationLineAsync(request with { UserId = Actor }, cancellationToken);
            return NoContent();
        });

    [HttpPost("reconciliations/complete")]
    public Task<IActionResult> CompleteReconciliation(CompleteAgencyBillReconciliationRequest request, CancellationToken cancellationToken)
        => MutateAsync(request.TenantId, async () =>
        {
            await service.CompleteReconciliationAsync(request with { UserId = Actor }, cancellationToken);
            return NoContent();
        });

    [HttpPost("finance-companies")]
    public Task<IActionResult> UpsertFinanceCompany(UpsertFinanceCompanyRequest request, CancellationToken cancellationToken)
        => MutateAsync(request.TenantId, async () => Ok(await service.UpsertFinanceCompanyAsync(request with { UserId = Actor }, cancellationToken)));

    [HttpPost("finance-agreements")]
    public Task<IActionResult> CreateFinanceAgreement(CreateFinanceAgreementRequest request, CancellationToken cancellationToken)
        => MutateAsync(request.TenantId, async () => Ok(await service.CreateFinanceAgreementAsync(request with { UserId = Actor }, cancellationToken)));

    [HttpPost("finance-agreements/funding")]
    public Task<IActionResult> UpdateFunding(UpdateFinanceAgreementFundingRequest request, CancellationToken cancellationToken)
        => MutateAsync(request.TenantId, async () =>
        {
            await service.UpdateFinanceAgreementFundingAsync(request with { UserId = Actor }, cancellationToken);
            return NoContent();
        });

    private Guid? Actor => AuthenticatedRequestContext.GetUserId(User);

    private async Task<IActionResult> MutateAsync(Guid tenantId, Func<Task<IActionResult>> action)
    {
        if (!AuthenticatedRequestContext.CanManageBilling(User, tenantId) || Actor is null || Actor == Guid.Empty) return Forbid();
        try { return await action(); }
        catch (ValidationException ex)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Billing validation failed", detail: ex.Message);
        }
        catch (ArgumentException ex)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Billing validation failed", detail: ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Billing operation could not be completed", detail: ex.Message);
        }
        catch (SqlException ex) when (ex.Number is >= 51000 and <= 51003 or >= 52620 and <= 52630 or 547 or 2601 or 2627)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Billing operation could not be completed", detail: ex.Message);
        }
    }
}
