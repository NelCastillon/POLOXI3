using Ams.Application.Common.Dtos;

namespace Ams.Application.Features.PremiumFinance;

public static class PremiumFinanceRules
{
    public static bool IsTerminalRequest(string status) => status is "Active" or "Declined" or "Cancelled";
    public static bool CanRecordOptions(PremiumFinanceDetailDto detail) => detail.Agreement is null && detail.Request.StatusCode is "Draft" or "OptionsRequested" or "OptionsReceived";
    public static bool CanSelectOption(PremiumFinanceDetailDto detail, PremiumFinanceQuoteOptionDto option) => detail.Agreement is null
        && detail.Request.StatusCode is "OptionsReceived" or "OptionSelected"
        && option.PremiumFinanceRequestId == detail.Request.PremiumFinanceRequestId && option.TenantId == detail.Request.TenantId
        && !option.IsSelected && option.StatusCode is "Received" or "NotSelected"
        && (option.QuoteExpirationDate is null || option.QuoteExpirationDate >= DateOnly.FromDateTime(DateTime.UtcNow));
    public static bool CanSubmitApplication(PremiumFinanceDetailDto detail) => detail.Agreement is null && detail.Request.StatusCode == "OptionSelected"
        && detail.QuoteOptions.Any(x => x.IsSelected && x.StatusCode == "Selected" && x.PremiumFinanceQuoteOptionId == detail.Request.SelectedQuoteOptionId
            && (x.QuoteExpirationDate is null || x.QuoteExpirationDate >= DateOnly.FromDateTime(DateTime.UtcNow)));
    public static bool CanServiceAgreement(PremiumFinanceDetailDto detail) => detail.Agreement is { StatusCode: not ("Cancelled" or "PaidOff") }
        && detail.Request.StatusCode is not ("Cancelled" or "Declined");
    public static bool CanCancel(PremiumFinanceDetailDto detail) => !IsTerminalRequest(detail.Request.StatusCode)
        && detail.Agreement?.FundingStatusCode != "Funded" && detail.Agreement?.StatusCode is not ("Active" or "PaidOff" or "Cancelled");

    public static IReadOnlyList<string> ManualRequestStatuses(PremiumFinanceDetailDto detail) => detail.Request.StatusCode == "Draft" && detail.Agreement is null ? ["OptionsRequested"] : [];

    public static void ValidateAgreement(PremiumFinanceAgreementDto agreement, UpdatePremiumFinanceAgreementRequest request)
    {
        var status = request.StatusCode ?? agreement.StatusCode;
        var application = request.ApplicationStatusCode ?? agreement.ApplicationStatusCode;
        var signature = request.SignatureStatusCode ?? agreement.SignatureStatusCode;
        var funding = request.FundingStatusCode ?? agreement.FundingStatusCode;
        var fundedDate = request.FundedDate ?? agreement.FundedDate;
        if (status == "Cancelled") throw new InvalidOperationException("Use the dedicated financing cancellation action.");
        if (funding == "Funded" && fundedDate is null || funding != "Funded" && fundedDate is not null)
            throw new InvalidOperationException("Funded status and funded date must be recorded together.");
        if (status == "Active" && (application != "Approved" || signature != "Signed" || funding != "Funded" || fundedDate is null))
            throw new InvalidOperationException("Activation requires provider approval, a signed agreement and dated funding confirmation.");
        if (agreement.StatusCode == "Active" && status is not ("Active" or "PaidOff") || agreement.FundingStatusCode == "Funded" && funding != "Funded")
            throw new InvalidOperationException("Active or funded agreements cannot regress; use the servicing settlement workflow.");
        if (status == "PaidOff" && ((request.AccountStatusCode ?? agreement.AccountStatusCode) != "PaidOff" || (request.PayoffAmount ?? agreement.PayoffAmount) != 0))
            throw new InvalidOperationException("Paid-off agreements require provider paid-off status and a recorded zero payoff balance.");
    }

    public static void ValidateSchedule(PremiumFinanceAgreementDto agreement, IReadOnlyList<PremiumFinancePaymentScheduleDto> existing, IReadOnlyList<PremiumFinanceScheduleItemRequest> items)
    {
        if (agreement.StatusCode is "PaidOff" or "Cancelled") throw new InvalidOperationException("Terminal agreements cannot change their payment schedule.");
        if (items.Count == 0 || items.Select(x => x.InstallmentNumber).Distinct().Count() != items.Count || items.Select(x => x.DueDate).Distinct().Count() != items.Count)
            throw new InvalidOperationException("Provide unique installment numbers and due dates.");
        if (agreement.PaymentCount is not null && items.Count != agreement.PaymentCount) throw new InvalidOperationException("Payment schedule count must match the selected financing option.");
        foreach (var item in items)
        {
            if (item.InstallmentNumber is < 1 or > 120 || item.ScheduledAmount < 0 || item.PaidAmount < 0 || item.PaidAmount > item.ScheduledAmount)
                throw new InvalidOperationException("Installment numbers and monetary amounts are invalid.");
            if (item.StatusCode == "Paid" && (item.PaidAmount != item.ScheduledAmount || item.PaidDate is null))
                throw new InvalidOperationException($"Paid installment {item.InstallmentNumber} requires the full scheduled amount and paid date.");
            if (item.PaidAmount > 0 && item.PaidDate is null) throw new InvalidOperationException("Payment evidence requires a paid date.");
            if (item.PrincipalAmount is not null && item.FinanceChargeAmount is not null && item.PrincipalAmount + item.FinanceChargeAmount != item.ScheduledAmount)
                throw new InvalidOperationException("Principal plus finance charge must equal the scheduled amount.");
        }
        foreach (var old in existing.Where(x => x.PaidAmount > 0 || x.PaidDate is not null || x.StatusCode == "Paid"))
        {
            var item = items.SingleOrDefault(x => x.InstallmentNumber == old.InstallmentNumber);
            if (item is null || item.PaidAmount < old.PaidAmount || (old.PaidAmount > 0 && item.PaidAmount is null)
                || item.DueDate != old.DueDate || item.ScheduledAmount != old.ScheduledAmount
                || item.PrincipalAmount != old.PrincipalAmount || item.FinanceChargeAmount != old.FinanceChargeAmount
                || (old.StatusCode == "Paid" && (item.StatusCode != "Paid" || item.PaidDate != old.PaidDate || item.PaidAmount != old.PaidAmount))
                || (old.ProviderPaymentReference is not null && item.ProviderPaymentReference != old.ProviderPaymentReference))
                throw new InvalidOperationException("Recorded payment history cannot be removed or overwritten by schedule synchronization.");
        }
    }
}
