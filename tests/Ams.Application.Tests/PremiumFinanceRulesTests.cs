using System.Text.Json;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.PremiumFinance;
using Xunit;

namespace Ams.Application.Tests;

public sealed class PremiumFinanceRulesTests
{
    private static PremiumFinanceAgreementDto Agreement(string status = "Pending") =>
        JsonSerializer.Deserialize<PremiumFinanceAgreementDto>($$"""{"StatusCode":"{{status}}","FundingStatusCode":"Pending"}""")!;

    private static readonly DateOnly Due = new(2030, 1, 15);
    private static PremiumFinancePaymentScheduleDto PaidRow() => new(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, Due, 100m, 90m, 10m, 100m, Due, "Paid", "payment-reference");
    private static PremiumFinanceScheduleItemRequest PaidItem() => new(1, Due, 100m, 90m, 10m, 100m, Due, "Paid", "payment-reference");

    [Fact]
    public void SchedulePreservesRecordedPaymentEvidence()
    {
        PremiumFinanceRules.ValidateSchedule(Agreement(), [PaidRow()], [PaidItem()]);
    }

    [Fact]
    public void ScheduleRejectsDiscardedPaymentEvidence()
    {
        Assert.Throws<InvalidOperationException>(() => PremiumFinanceRules.ValidateSchedule(
            Agreement(), [PaidRow()], [PaidItem() with { PaidAmount = null, PaidDate = null, StatusCode = "Scheduled" }]));
        Assert.Throws<InvalidOperationException>(() => PremiumFinanceRules.ValidateSchedule(
            Agreement(), [PaidRow()], [PaidItem() with { ProviderPaymentReference = null }]));
        Assert.Throws<InvalidOperationException>(() => PremiumFinanceRules.ValidateSchedule(
            Agreement(), [PaidRow()], [PaidItem() with { InstallmentNumber = 2 }]));
    }

    [Theory]
    [InlineData("PaidOff")]
    [InlineData("Cancelled")]
    public void TerminalAgreementsCannotReplaceSchedules(string status)
    {
        Assert.Throws<InvalidOperationException>(() => PremiumFinanceRules.ValidateSchedule(Agreement(status), [], [PaidItem()]));
    }

    [Fact]
    public void PaidStatusRequiresFullAmountAndDate()
    {
        Assert.Throws<InvalidOperationException>(() => PremiumFinanceRules.ValidateSchedule(Agreement(), [], [PaidItem() with { PaidAmount = 50m }]));
        Assert.Throws<InvalidOperationException>(() => PremiumFinanceRules.ValidateSchedule(Agreement(), [], [PaidItem() with { PaidDate = null }]));
    }

    [Fact]
    public void ScheduleRequiresUniqueInstallmentsAndConsistentAmounts()
    {
        Assert.Throws<InvalidOperationException>(() => PremiumFinanceRules.ValidateSchedule(Agreement(), [], [PaidItem(), PaidItem()]));
        Assert.Throws<InvalidOperationException>(() => PremiumFinanceRules.ValidateSchedule(Agreement(), [], [PaidItem() with { PrincipalAmount = 80m }]));
    }

    [Fact]
    public void ActivationRequiresApprovalSignatureAndDatedFunding()
    {
        var update = JsonSerializer.Deserialize<UpdatePremiumFinanceAgreementRequest>("""{"StatusCode":"Active"}""")!;
        Assert.Throws<InvalidOperationException>(() => PremiumFinanceRules.ValidateAgreement(Agreement(), update));
        PremiumFinanceRules.ValidateAgreement(Agreement(), update with
        {
            ApplicationStatusCode = "Approved", SignatureStatusCode = "Signed", FundingStatusCode = "Funded", FundedDate = Due
        });
    }

    [Fact]
    public void DirectAgreementCancellationCannotBypassDedicatedAction()
    {
        var update = JsonSerializer.Deserialize<UpdatePremiumFinanceAgreementRequest>("""{"StatusCode":"Cancelled"}""")!;
        Assert.Throws<InvalidOperationException>(() => PremiumFinanceRules.ValidateAgreement(Agreement(), update));
    }
}
