using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.Billing;
using Ams.Application.Services;
using Xunit;

namespace Ams.Application.Tests;

public sealed class AgencyBillServiceValidationTests
{
    private static AgencyBillService Service() => new(DispatchProxy.Create<IAgencyBillRepository, RejectRepository>());

    [Fact]
    public async Task WorkspaceRejectsEmptyTenantBeforeDatabaseAccess()
        => await Assert.ThrowsAsync<ValidationException>(() => Service().GetWorkspaceAsync(Guid.Empty));

    [Fact]
    public async Task AllocationRequiresRetryKey()
        => await Assert.ThrowsAsync<ValidationException>(() => Service().AllocatePaymentAsync(Allocation()));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1.001)]
    public async Task AllocationRejectsInvalidMoney(double amount)
        => await Assert.ThrowsAsync<ValidationException>(() => Service().AllocatePaymentAsync(Allocation() with { AllocationAmount = (decimal)amount, IdempotencyKey = Guid.NewGuid() }));

    [Fact]
    public async Task AllocationRejectsEmptyPaymentIdentifier()
        => await Assert.ThrowsAsync<ValidationException>(() => Service().AllocatePaymentAsync(Allocation() with { PaymentId = Guid.Empty, IdempotencyKey = Guid.NewGuid() }));

    [Fact]
    public async Task SynchronizationRejectsInvertedDates()
        => await Assert.ThrowsAsync<ValidationException>(() => Service().SynchronizeAsync(new(Guid.NewGuid(), new(2026, 2, 1), new(2026, 1, 1), null)));

    [Fact]
    public async Task ReconciliationRejectsInvertedPeriod()
        => await Assert.ThrowsAsync<ValidationException>(() => Service().CreateReconciliationAsync(new(Guid.NewGuid(), "Statement", new(2026, 2, 1), new(2026, 2, 1), new(2026, 1, 1), 100m, null)));

    [Fact]
    public async Task ReconciliationLineRequiresAuthoritativeSource()
        => await Assert.ThrowsAsync<ValidationException>(() => Service().AddReconciliationLineAsync(new(Guid.NewGuid(), Guid.NewGuid(), null, null, null, 100m, 100m, null, null)));

    [Fact]
    public async Task ReversalRequiresExplanation()
        => await Assert.ThrowsAsync<ValidationException>(() => Service().ReverseAllocationAsync(new(Guid.NewGuid(), Guid.NewGuid(), " ", null)));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task CorrectionRequiresEvidence(string reason)
        => await Assert.ThrowsAsync<ValidationException>(() => Service().UpdateReconciliationLineAsync(new(Guid.NewGuid(), Guid.NewGuid(), 1m, reason, null)));

    [Fact]
    public async Task CorrectionRejectsEmptyLineIdentifier()
        => await Assert.ThrowsAsync<ValidationException>(() => Service().UpdateReconciliationLineAsync(new(Guid.NewGuid(), Guid.Empty, 1m, "Evidence", null)));

    [Fact]
    public async Task CorrectionRejectsFractionalCents()
        => await Assert.ThrowsAsync<ValidationException>(() => Service().UpdateReconciliationLineAsync(new(Guid.NewGuid(), Guid.NewGuid(), 1.001m, "Evidence", null)));

    [Fact]
    public async Task CorrectionRejectsDatabaseAmountOverflow()
        => await Assert.ThrowsAsync<ValidationException>(() => Service().UpdateReconciliationLineAsync(new(Guid.NewGuid(), Guid.NewGuid(), 10000000000000000m, "Evidence", null)));

    [Fact]
    public async Task ReferralReviewRequiresNotes()
        => await Assert.ThrowsAsync<ValidationException>(() => Service().ReviewNonPaymentReferralAsync(new(Guid.NewGuid(), Guid.NewGuid(), "Approved", " ", null)));

    [Fact]
    public async Task NoticeRejectsInvalidRecipientEmail()
        => await Assert.ThrowsAsync<ValidationException>(() => Service().CreateLateNoticeAsync(new(Guid.NewGuid(), Guid.NewGuid(), null, "Late1", "Email", "not-an-email", null)));

    [Theory]
    [InlineData(100.01, 3)]
    [InlineData(10, 7)]
    [InlineData(120.01, 120)]
    public void InstallmentSplitsPreserveEveryCent(double amount, int count)
    {
        var installments = AgencyBillRules.SplitInstallments((decimal)amount, count);
        Assert.Equal(count, installments.Count);
        Assert.Equal((decimal)amount, installments.Sum());
        Assert.All(installments, value => Assert.Equal(decimal.Round(value, 2), value));
    }

    private static AllocateAgencyBillPaymentRequest Allocation() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, 1m, null, null);

    public class RejectRepository : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => throw new Xunit.Sdk.XunitException("Invalid billing requests must not access persistence.");
    }
}
