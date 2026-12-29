using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.Tenants;

public sealed class UpdateTenantDomainRedirectRequest
{
    [StringLength(500), TenantDomainRedirect]
    public string? RedirectTarget { get; set; }
    public string? Notes { get; set; }
}
