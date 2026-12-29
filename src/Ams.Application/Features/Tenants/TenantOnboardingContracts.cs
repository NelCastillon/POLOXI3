using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.Tenants;

public sealed class SubmitTenantOnboardingRequest
{
    [Required(ErrorMessage = "Enter your agency name."), StringLength(200, ErrorMessage = "Agency name must be 200 characters or fewer.")]
    public string AgencyName { get; set; } = string.Empty;
    [Required(ErrorMessage = "Enter the administrator's full name."), StringLength(300, ErrorMessage = "Administrator name must be 300 characters or fewer.")]
    public string AdministratorName { get; set; } = string.Empty;
    [Required(ErrorMessage = "Enter the administrator's email address."), EmailAddress(ErrorMessage = "Enter a valid email address, such as name@agency.com."), StringLength(254, ErrorMessage = "Email address must be 254 characters or fewer.")]
    public string AdministratorEmail { get; set; } = string.Empty;
}

public sealed record VerifyTenantOnboardingRequest
{
    public VerifyTenantOnboardingRequest(string token) => Token = token;

    [Required, StringLength(64, MinimumLength = 64)]
    public string Token { get; init; }
}

public sealed record ReviewTenantOnboardingRequest
{
    public ReviewTenantOnboardingRequest(bool approve, string notes) => (Approve, Notes) = (approve, notes);

    public bool Approve { get; init; }

    [Required, StringLength(2000)]
    public string Notes { get; init; }
}
public sealed record TenantOnboardingRequestDto(Guid RequestId, string AgencyName, string AdministratorName, string AdministratorEmail, string StatusCode, DateTime CreatedDateUtc, DateTime? VerifiedDateUtc, DateTime? ReviewedDateUtc, string? ReviewNotes, Guid? ProvisionedTenantId = null);

public interface ITenantOnboardingService
{
    Task SubmitAsync(SubmitTenantOnboardingRequest request, CancellationToken cancellationToken);
    Task<bool> VerifyAsync(string token, CancellationToken cancellationToken);
    Task<IReadOnlyList<TenantOnboardingRequestDto>> GetRequestsAsync(CancellationToken cancellationToken);
    Task ReviewAsync(Guid requestId, ReviewTenantOnboardingRequest request, Guid actorId, CancellationToken cancellationToken);
    Task<Guid> CompleteRegistryAsync(Guid requestId, Guid actorId, CancellationToken cancellationToken);
}
