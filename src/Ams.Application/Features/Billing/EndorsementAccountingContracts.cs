using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.Billing;

public sealed class EndorsementChartAccountDto
{
    public string AccountCode { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
}

public sealed class EndorsementAccountingOption
{
    public Guid PolicyAccountingOptionId { get; set; }
    public Guid TenantId { get; set; }
    public string OptionGroupCode { get; set; } = string.Empty;
    public string OptionCode { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? TextValue { get; set; }
    public decimal? NumericValue { get; set; }
    public bool IsDefault { get; set; }
}

public sealed record UpdateEndorsementAccountingOptionRequest(
    [property: Required] Guid TenantId,
    [property: StringLength(500)] string? TextValue,
    [property: Range(0, 3650)] decimal? NumericValue,
    bool IsDefault) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (TenantId == Guid.Empty) yield return new ValidationResult("Tenant is required.", [nameof(TenantId)]);
    }
}

public sealed class EndorsementCreditDto
{
    public Guid CreditId { get; set; }
    public Guid EndorsementId { get; set; }
    public Guid PolicyId { get; set; }
    public Guid AccountId { get; set; }
    public Guid JournalEntryId { get; set; }
    public string AccountName { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = string.Empty;
    public decimal OriginalAmount { get; set; }
    public decimal AppliedAmount { get; set; }
    public decimal BalanceAmount { get; set; }
    public DateTime CreatedDateUtc { get; set; }
}

public sealed class EndorsementCreditTargetDto
{
    public Guid AgencyBillInstallmentId { get; set; }
    public string ReceivableNumber { get; set; } = string.Empty;
    public int InstallmentNumber { get; set; }
    public DateTime DueDate { get; set; }
    public decimal BalanceAmount { get; set; }
}

public sealed class EndorsementCreditAllocationDto
{
    public Guid AllocationId { get; set; }
    public Guid AgencyBillInstallmentId { get; set; }
    public decimal Amount { get; set; }
    public Guid JournalEntryId { get; set; }
    public Guid? ReversalJournalEntryId { get; set; }
    public DateTime CreatedDateUtc { get; set; }
    public string? Notes { get; set; }
}

public sealed record AllocateEndorsementCreditRequest(
    [property: Required] Guid TenantId,
    [property: Required] Guid AllocationId,
    [property: Required] Guid AgencyBillInstallmentId,
    [property: Range(typeof(decimal), "0.01", "9999999999999999.99")] decimal Amount,
    [property: StringLength(1000)] string? Notes) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (TenantId == Guid.Empty) yield return new ValidationResult("Tenant is required.", [nameof(TenantId)]);
        if (AllocationId == Guid.Empty) yield return new ValidationResult("Allocation request ID is required.", [nameof(AllocationId)]);
        if (AgencyBillInstallmentId == Guid.Empty) yield return new ValidationResult("Invoice installment is required.", [nameof(AgencyBillInstallmentId)]);
        if (Amount != decimal.Round(Amount, 2)) yield return new ValidationResult("Allocation amount cannot exceed two decimal places.", [nameof(Amount)]);
    }
}

public interface IEndorsementAccountingRepository
{
    Task<IReadOnlyList<EndorsementChartAccountDto>> GetChartAccountsAsync(Guid tenantId, CancellationToken ct);
    Task<IReadOnlyList<EndorsementAccountingOption>> GetOptionsAsync(Guid tenantId, CancellationToken ct);
    Task UpdateOptionAsync(Guid optionId, UpdateEndorsementAccountingOptionRequest request, Guid? userId, CancellationToken ct);
    Task<IReadOnlyList<EndorsementCreditDto>> GetCreditsAsync(Guid tenantId, CancellationToken ct);
    Task<IReadOnlyList<EndorsementCreditTargetDto>> GetTargetsAsync(Guid tenantId, Guid creditId, CancellationToken ct);
    Task<IReadOnlyList<EndorsementCreditAllocationDto>> GetAllocationsAsync(Guid tenantId, Guid creditId, CancellationToken ct);
    Task AllocateAsync(Guid creditId, AllocateEndorsementCreditRequest request, Guid? userId, CancellationToken ct);
    Task ReverseAsync(Guid tenantId, Guid creditId, Guid allocationId, Guid? userId, CancellationToken ct);
}
