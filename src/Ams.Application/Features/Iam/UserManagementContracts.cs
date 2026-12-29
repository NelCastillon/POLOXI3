using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.Iam;

public sealed record UserTeamOption(Guid TeamId, Guid TenantId, string TeamName, string? TeamCode);
public sealed record UserMembership(Guid UserTeamId, Guid TenantId, Guid UserId, Guid TeamId, string TeamName,
    DateTime CreatedDateUtc, Guid? CreatedByUserId, DateTime? ModifiedDateUtc, Guid? ModifiedByUserId, bool IsDeleted);
public sealed record UserInvitationDto(Guid InvitationId, Guid TenantId, string Email, Guid RoleId, string RoleName,
    DateTime ExpiresDateUtc, DateTime? AcceptedDateUtc, DateTime? RevokedDateUtc, string? DeliveryStatus,
    DateTime CreatedDateUtc, Guid? CreatedByUserId, DateTime? ModifiedDateUtc, Guid? ModifiedByUserId, bool IsDeleted);
public sealed record InviteManagedUserRequest
{
    public InviteManagedUserRequest(string email, Guid roleId) => (Email, RoleId) = (email, roleId);
    [Required, EmailAddress, StringLength(254)] public string Email { get; init; }
    [Required] public Guid RoleId { get; init; }
}
public sealed record AssignManagedUserTeamRequest
{
    public AssignManagedUserTeamRequest(Guid teamId) => TeamId = teamId;
    [Required] public Guid TeamId { get; init; }
}
public sealed record AcceptManagedUserInvitationRequest
{
    public AcceptManagedUserInvitationRequest(string token, string firstName, string lastName, string password, string confirmPassword)
        => (Token, FirstName, LastName, Password, ConfirmPassword) = (token, firstName, lastName, password, confirmPassword);
    [Required, StringLength(64, MinimumLength = 64), RegularExpression("^[A-Fa-f0-9]{64}$")] public string Token { get; init; }
    [Required, StringLength(100)] public string FirstName { get; init; }
    [Required, StringLength(100)] public string LastName { get; init; }
    [Required, StringLength(256, MinimumLength = 12)] public string Password { get; init; }
    [Required, StringLength(256), Compare(nameof(Password))] public string ConfirmPassword { get; init; }
}

public interface IUserManagementWorkflowService
{
    Task<IReadOnlyList<string>> GetUserTypesAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<IReadOnlyList<UserTeamOption>> GetTeamsAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<IReadOnlyList<UserMembership>> GetMembershipsAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);
    Task AssignTeamAsync(Guid tenantId, Guid userId, Guid teamId, Guid actorId, CancellationToken cancellationToken);
    Task ResetMfaAsync(Guid tenantId, Guid userId, Guid actorId, CancellationToken cancellationToken);
    Task<IReadOnlyList<UserInvitationDto>> GetInvitationsAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<Guid> InviteAsync(Guid tenantId, InviteManagedUserRequest request, Guid actorId, CancellationToken cancellationToken);
    Task AcceptAsync(AcceptManagedUserInvitationRequest request, CancellationToken cancellationToken);
}
