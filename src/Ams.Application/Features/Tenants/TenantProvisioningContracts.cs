using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.Tenants;

public sealed record TenantAdministratorInvitationDto(Guid InvitationId, Guid TenantId, string AdministratorEmail,
    DateTime ExpiresDateUtc, DateTime? AcceptedDateUtc, DateTime? RevokedDateUtc, string? DeliveryStatus);

public sealed record AcceptTenantAdministratorInvitationRequest
{
    public AcceptTenantAdministratorInvitationRequest(string token, string password, string confirmPassword)
        => (Token, Password, ConfirmPassword) = (token, password, confirmPassword);

    [Required, StringLength(64, MinimumLength = 64), RegularExpression("^[A-Fa-f0-9]{64}$")]
    public string Token { get; init; }

    [Required, StringLength(256, MinimumLength = 12)]
    public string Password { get; init; }

    [Required, StringLength(256), Compare(nameof(Password))]
    public string ConfirmPassword { get; init; }
}

public sealed class TenantProvisioningSetupRequest
{
    [Required] public Guid SourceTenantId { get; set; }
    [Required, StringLength(255)] public string LegalName { get; set; } = "";
    [Required, StringLength(100)] public string ContactFirstName { get; set; } = "";
    [Required, StringLength(100)] public string ContactLastName { get; set; } = "";
    [Required, EmailAddress, StringLength(200)] public string ContactEmail { get; set; } = "";
    [Required, StringLength(20)] public string ContactPhone { get; set; } = "";
    [Required, StringLength(255)] public string StreetAddress { get; set; } = "";
    [Required, StringLength(100)] public string City { get; set; } = "";
    [Required, StringLength(50)] public string State { get; set; } = "";
    [Required, StringLength(10)] public string ZipCode { get; set; } = "";
    [Required, StringLength(255)] public string BranchName { get; set; } = "";
    [Required, StringLength(50)] public string BranchCode { get; set; } = "";
}

public interface ITenantProvisioningService
{
    Task<IReadOnlyList<TenantAdministratorInvitationDto>> GetInvitationsAsync(Guid tenantId, CancellationToken cancellationToken);
    Task IssueAsync(Guid tenantId, Guid actorId, CancellationToken cancellationToken);
    Task RevokeAsync(Guid tenantId, Guid invitationId, Guid actorId, CancellationToken cancellationToken);
    Task AcceptAsync(AcceptTenantAdministratorInvitationRequest request, CancellationToken cancellationToken);
    Task SetupAsync(Guid tenantId, TenantProvisioningSetupRequest request, Guid actorId, CancellationToken cancellationToken);
}
