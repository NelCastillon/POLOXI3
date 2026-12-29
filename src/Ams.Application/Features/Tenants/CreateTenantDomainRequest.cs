using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.Tenants;

public sealed class CreateTenantDomainRequest
{
    public Guid TenantId { get; set; }
    [Required, StringLength(253), TenantDomainHost]
    public string DomainName { get; set; } = "";
    public bool IsPrimary { get; set; }
    [StringLength(500), TenantDomainRedirect]
    public string? RedirectTarget { get; set; }
    public string? Notes { get; set; }
    public Guid? CreatedByUserId { get; set; }
}
