using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Ams.Application.Common.Time;

namespace Ams.Application.Features.PolicyLifecycle;

public abstract class PolicyScheduleRecord : IValidatableObject
{
    public Guid TenantId { get; set; }
    public Guid PolicyId { get; set; }
    public Guid? SourceDocumentId { get; set; }
    [StringLength(250)] public string? SourceReference { get; set; }
    [JsonConverter(typeof(NullableStoredUtcJsonConverter))] public DateTime? VerifiedDateUtc { get; set; }
    public Guid? VerifiedByUserId { get; set; }
    public bool ConfirmVerifiedSource { get; set; }
    [JsonConverter(typeof(StoredUtcJsonConverter))] public DateTime CreatedDateUtc { get; set; }
    public Guid? CreatedByUserId { get; set; }
    [JsonConverter(typeof(NullableStoredUtcJsonConverter))] public DateTime? ModifiedDateUtc { get; set; }
    public Guid? ModifiedByUserId { get; set; }
    public bool IsDeleted { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public virtual IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (TenantId == Guid.Empty || PolicyId == Guid.Empty) yield return new("Tenant and policy are required.");
        if (SourceDocumentId.HasValue && (SourceDocumentId == Guid.Empty || string.IsNullOrWhiteSpace(SourceReference) || !ConfirmVerifiedSource))
            yield return new("Select a policy document, identify its source reference, and confirm verification before importing.");
    }
}

public sealed class PolicyLocationRecord : PolicyScheduleRecord
{
    public Guid PolicyLocationId { get; set; }
    [Required, StringLength(50)] public string LocationNumber { get; set; } = string.Empty;
    [StringLength(250)] public string? Description { get; set; }
    [Required, StringLength(250)] public string AddressLine1 { get; set; } = string.Empty;
    [StringLength(250)] public string? AddressLine2 { get; set; }
    [Required, StringLength(100)] public string City { get; set; } = string.Empty;
    [Required, StringLength(100)] public string StateProvince { get; set; } = string.Empty;
    [Required, StringLength(20)] public string PostalCode { get; set; } = string.Empty;
    [Required, StringLength(2, MinimumLength = 2)] public string CountryCode { get; set; } = string.Empty;
}

public sealed class PolicyReinsuranceRecord : PolicyScheduleRecord
{
    public Guid PolicyReinsuranceId { get; set; }
    [Required, StringLength(100)] public string AgreementReference { get; set; } = string.Empty;
    [Required, StringLength(250)] public string ReinsurerName { get; set; } = string.Empty;
    [Required] public DateOnly EffectiveDate { get; set; }
    [Required] public DateOnly ExpirationDate { get; set; }
    [Required, StringLength(3, MinimumLength = 3)] public string CurrencyCode { get; set; } = string.Empty;
    [Range(typeof(decimal), "0", "100")] public decimal? CededSharePercent { get; set; }
    [Range(typeof(decimal), "0", "9999999999999999.99")] public decimal? CededPremium { get; set; }
    [Range(typeof(decimal), "0", "9999999999999999.99")] public decimal? AttachmentAmount { get; set; }
    [Range(typeof(decimal), "0", "9999999999999999.99")] public decimal? LimitAmount { get; set; }
    [StringLength(2000)] public string? Notes { get; set; }
    public override IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var error in base.Validate(validationContext)) yield return error;
        if (EffectiveDate == default || ExpirationDate <= EffectiveDate) yield return new("Expiration must be later than the effective date.", [nameof(ExpirationDate)]);
    }
}

public sealed class DeletePolicyScheduleRequest
{
    public Guid TenantId { get; set; }
    public Guid PolicyId { get; set; }
    [Required, MinLength(8), MaxLength(8)] public byte[] RowVersion { get; set; } = [];
    public bool ConfirmRemoval { get; set; }
}

public sealed class PolicySchedulesDto
{
    public IReadOnlyList<PolicyScheduleOption> Countries { get; set; } = [];
    public IReadOnlyList<PolicyScheduleOption> Currencies { get; set; } = [];
    public IReadOnlyList<PolicyLocationRecord> Locations { get; set; } = [];
    public IReadOnlyList<PolicyReinsuranceRecord> Reinsurance { get; set; } = [];
}

public sealed record PolicyScheduleOption(string Code, string Name);
