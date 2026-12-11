using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.Tenants;

public sealed class CreateTenantRequest
{
    [Required, StringLength(50)]
    public string TenantCode { get; set; } = string.Empty;
    [Required, StringLength(200)]
    public string TenantName { get; set; } = string.Empty;
    [Required, StringLength(50)]
    public string PlanCode { get; set; } = string.Empty;
    [Required, StringLength(100)]
    public string RegionCode { get; set; } = string.Empty;
    [Required, StringLength(50), RegularExpression("^Shared$", ErrorMessage = "Only shared-database tenancy is supported.")]
    public string IsolationMode { get; set; } = "Shared";
    [StringLength(253)]
    public string? PrimaryDomain { get; set; }
    [Required, StringLength(20)]
    public string Locale { get; set; } = "en-US";
    [Required, StringLength(10)]
    public string CurrencyCode { get; set; } = "USD";
    [Required, StringLength(100)]
    public string TimeZoneId { get; set; } = "UTC";
    public DateTime? GoLiveDateUtc { get; set; }
    public Guid? CreatedByUserId { get; set; }
}
