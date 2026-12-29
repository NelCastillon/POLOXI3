using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Ams.Application;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Communications;
using Ams.Application.Features.Iam;
using Dapper;
using Microsoft.Extensions.Configuration;

namespace Ams.Infrastructure.Services;

public sealed class UserManagementWorkflowService(ISqlConnectionFactory connections, IPromotionTransaction transactions,
    INotificationDeliveryService notifications, IConfiguration configuration) : IUserManagementWorkflowService
{
    public static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token.ToUpperInvariant())));

    public async Task<IReadOnlyList<string>> GetUserTypesAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
        return (await cn.QueryAsync<string>(new CommandDefinition("SELECT DISTINCT UserTypeCode FROM IAM.[User] WHERE TenantId=@tenantId AND IsDeleted=0 AND NULLIF(UserTypeCode,N'') IS NOT NULL ORDER BY UserTypeCode", new { tenantId }, cancellationToken: cancellationToken))).AsList();
    }

    public async Task<IReadOnlyList<UserTeamOption>> GetTeamsAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
        return (await cn.QueryAsync<UserTeamOption>(new CommandDefinition("SELECT TeamId,TenantId,TeamName,TeamCode FROM Agency.Team WHERE TenantId=@tenantId AND IsActive=1 AND IsDeleted=0 ORDER BY TeamName", new { tenantId }, cancellationToken: cancellationToken))).AsList();
    }

    public async Task<IReadOnlyList<UserMembership>> GetMembershipsAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
        return (await cn.QueryAsync<UserMembership>(new CommandDefinition("SELECT m.UserTeamId,m.TenantId,m.UserId,m.TeamId,t.TeamName,m.CreatedDateUtc,m.CreatedByUserId,m.ModifiedDateUtc,m.ModifiedByUserId,m.IsDeleted FROM IAM.UserTeam m JOIN Agency.Team t ON t.TeamId=m.TeamId AND t.TenantId=m.TenantId AND t.IsDeleted=0 WHERE m.TenantId=@tenantId AND m.UserId=@userId AND m.IsDeleted=0 ORDER BY t.TeamName", new { tenantId, userId }, cancellationToken: cancellationToken))).AsList();
    }

    public async Task AssignTeamAsync(Guid tenantId, Guid userId, Guid teamId, Guid actorId, CancellationToken cancellationToken)
    {
        if (teamId == Guid.Empty || actorId == Guid.Empty) throw new ValidationException("A team and authenticated actor are required.");
        await transactions.ExecuteAsync(tenantId, userId, async () =>
        {
            using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
            await cn.ExecuteAsync(new CommandDefinition("""
IF NOT EXISTS(SELECT 1 FROM IAM.[User] WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND UserId=@userId AND IsDeleted=0) THROW 51000,'User is not available in this tenant.',1;
IF NOT EXISTS(SELECT 1 FROM Agency.Team WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND TeamId=@teamId AND IsActive=1 AND IsDeleted=0) THROW 51000,'Team is not active in this tenant.',1;
IF NOT EXISTS(SELECT 1 FROM IAM.UserTeam WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND UserId=@userId AND TeamId=@teamId AND IsDeleted=0)
BEGIN
    INSERT IAM.UserTeam(UserTeamId,TenantId,UserId,TeamId,CreatedByUserId) VALUES(NEWID(),@tenantId,@userId,@teamId,@actorId);
    INSERT Audit.AuditLog(AuditLogId,TenantId,UserId,Action,EntityName,EntityId,CreatedDateUtc) VALUES(NEWID(),@tenantId,@actorId,N'User team assigned',N'User',@userId,SYSUTCDATETIME());
END;
UPDATE Agency.Team SET MemberCount=(SELECT COUNT(*) FROM IAM.UserTeam WHERE TenantId=@tenantId AND TeamId=@teamId AND IsDeleted=0),ModifiedDateUtc=SYSUTCDATETIME() WHERE TenantId=@tenantId AND TeamId=@teamId;
""", new { tenantId, userId, teamId, actorId }, cancellationToken: cancellationToken));
            return true;
        }, cancellationToken);
    }

    public async Task ResetMfaAsync(Guid tenantId, Guid userId, Guid actorId, CancellationToken cancellationToken)
    {
        await transactions.ExecuteAsync(tenantId, userId, async () =>
        {
            using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
            await cn.ExecuteAsync(new CommandDefinition("""
IF NOT EXISTS(SELECT 1 FROM IAM.[User] WHERE TenantId=@tenantId AND UserId=@userId AND IsDeleted=0) THROW 51000,'User is not available in this tenant.',1;
UPDATE IAM.MfaDevice SET IsDeleted=1,IsActive=0 WHERE UserId=@userId AND IsDeleted=0;
INSERT Audit.AuditLog(AuditLogId,TenantId,UserId,Action,EntityName,EntityId,CreatedDateUtc) VALUES(NEWID(),@tenantId,@actorId,N'User MFA devices reset',N'User',@userId,SYSUTCDATETIME());
""", new { tenantId, userId, actorId }, cancellationToken: cancellationToken));
            return true;
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<UserInvitationDto>> GetInvitationsAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
        return (await cn.QueryAsync<UserInvitationDto>(new CommandDefinition("""
SELECT i.InvitationId,i.TenantId,i.Email,i.RoleId,r.RoleName,i.ExpiresDateUtc,i.AcceptedDateUtc,i.RevokedDateUtc,n.DeliveryStatus,
i.CreatedDateUtc,i.CreatedByUserId,i.ModifiedDateUtc,i.ModifiedByUserId,i.IsDeleted
FROM IAM.UserInvitation i JOIN IAM.Role r ON r.RoleId=i.RoleId AND r.TenantId=i.TenantId
LEFT JOIN Core.Notification n ON n.NotificationId=i.NotificationId AND n.TenantId=i.TenantId
WHERE i.TenantId=@tenantId AND i.IsDeleted=0 ORDER BY i.CreatedDateUtc DESC;
""", new { tenantId }, cancellationToken: cancellationToken))).AsList();
    }

    public async Task<Guid> InviteAsync(Guid tenantId, InviteManagedUserRequest request, Guid actorId, CancellationToken cancellationToken)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        if (request.RoleId == Guid.Empty || actorId == Guid.Empty) throw new ValidationException("A role and authenticated actor are required.");
        if (!Uri.TryCreate(configuration["UserManagement:PublicOrigin"], UriKind.Absolute, out var origin) || origin.Scheme != "https" || origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0 || origin.UserInfo.Length != 0)
            throw new ValidationException("Configure UserManagement:PublicOrigin with the secure public Web origin before sending invitations.");
        return await transactions.ExecuteAsync(tenantId, tenantId, async () =>
        {
            using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var invitationId = Guid.NewGuid();
            var email = request.Email.Trim().ToLowerInvariant();
            await cn.ExecuteAsync(new CommandDefinition("""
IF NOT EXISTS(SELECT 1 FROM Core.Tenant WHERE TenantId=@tenantId AND IsActive=1 AND IsDeleted=0) THROW 51000,'An active tenant is required.',1;
IF NOT EXISTS(SELECT 1 FROM IAM.Role WHERE TenantId=@tenantId AND RoleId=@RoleId AND IsActive=1 AND IsDeleted=0 AND RoleCode NOT IN(N'SYSTEM_ADMIN',N'TENANT_ADMIN')) THROW 51000,'Select an active, non-administrator role in this tenant.',1;
IF EXISTS(SELECT 1 FROM IAM.[User] WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND Email=@email AND IsDeleted=0) THROW 51000,'This email already belongs to a user in this tenant.',1;
IF NOT EXISTS(SELECT 1 FROM Core.NotificationDeliveryProvider WHERE (TenantId=@tenantId OR TenantId IS NULL) AND ChannelCode=N'Email' AND IsActive=1 AND IsDeleted=0 AND NULLIF(EndpointReference,N'') IS NOT NULL AND NULLIF(SenderAddress,N'') IS NOT NULL) THROW 51000,'Email delivery is not configured.',1;
UPDATE IAM.UserInvitation SET RevokedDateUtc=SYSUTCDATETIME(),ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@actorId WHERE TenantId=@tenantId AND Email=@email AND AcceptedDateUtc IS NULL AND RevokedDateUtc IS NULL AND IsDeleted=0;
INSERT IAM.UserInvitation(InvitationId,TenantId,Email,RoleId,TokenHash,ExpiresDateUtc,CreatedByUserId) VALUES(@invitationId,@tenantId,@email,@RoleId,@hash,DATEADD(hour,48,SYSUTCDATETIME()),@actorId);
""", new { tenantId, request.RoleId, actorId, email, invitationId, hash = HashToken(token) }, cancellationToken: cancellationToken));
            var url = new Uri(origin, "/signup/user-invitation").AbsoluteUri + "#" + token;
            var notificationId = await notifications.QueueEmailAsync(new QueueEmailNotificationRequest(tenantId, email, null,
                "AgencyBinder user invitation", $"You have been invited to AgencyBinder. Open {url} to choose your password and complete registration. This single-use invitation expires in 48 hours.", false,
                null, "UserInvitation", invitationId, $"user-invitation:{invitationId:N}", "Normal", "Onboarding", actorId, []), cancellationToken);
            await cn.ExecuteAsync(new CommandDefinition("UPDATE IAM.UserInvitation SET NotificationId=@notificationId WHERE TenantId=@tenantId AND InvitationId=@invitationId; INSERT Audit.AuditLog(AuditLogId,TenantId,UserId,Action,EntityName,EntityId,CreatedDateUtc) VALUES(NEWID(),@tenantId,@actorId,N'User invitation queued',N'UserInvitation',@invitationId,SYSUTCDATETIME());", new { tenantId, notificationId, invitationId, actorId }, cancellationToken: cancellationToken));
            return invitationId;
        }, cancellationToken);
    }

    public async Task AcceptAsync(AcceptManagedUserInvitationRequest request, CancellationToken cancellationToken)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        if (string.IsNullOrWhiteSpace(request.FirstName) || string.IsNullOrWhiteSpace(request.LastName) || !AuthenticationPassword.IsStrong(request.Password))
            throw new ValidationException("Names are required. Password must contain uppercase, lowercase, a number, and a symbol.");
        var password = AuthenticationPassword.Create(request.Password);
        using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = cn.BeginTransaction(System.Data.IsolationLevel.Serializable);
        await cn.ExecuteAsync(new CommandDefinition("""
DECLARE @tenantId UNIQUEIDENTIFIER,@invitationId UNIQUEIDENTIFIER,@roleId UNIQUEIDENTIFIER,@email NVARCHAR(254),@actorId UNIQUEIDENTIFIER;
SELECT @tenantId=TenantId,@invitationId=InvitationId,@roleId=RoleId,@email=Email,@actorId=CreatedByUserId
FROM IAM.UserInvitation WITH(UPDLOCK,HOLDLOCK) WHERE TokenHash=@hash AND AcceptedDateUtc IS NULL AND RevokedDateUtc IS NULL AND ExpiresDateUtc>SYSUTCDATETIME() AND IsDeleted=0;
IF @invitationId IS NULL THROW 51000,'Invitation is invalid, expired, revoked or already accepted.',1;
IF NOT EXISTS(SELECT 1 FROM Core.Tenant WHERE TenantId=@tenantId AND IsActive=1 AND IsDeleted=0) THROW 51000,'The tenant is not active.',1;
IF NOT EXISTS(SELECT 1 FROM IAM.Role WHERE TenantId=@tenantId AND RoleId=@roleId AND IsActive=1 AND IsDeleted=0 AND RoleCode NOT IN(N'SYSTEM_ADMIN',N'TENANT_ADMIN')) THROW 51000,'The invited role is no longer available.',1;
IF EXISTS(SELECT 1 FROM IAM.[User] WHERE TenantId=@tenantId AND Email=@email AND IsDeleted=0) THROW 51000,'This email already belongs to a user.',1;
DECLARE @userId UNIQUEIDENTIFIER=NEWID();
INSERT IAM.[User](UserId,TenantId,UserName,Email,NormalizedEmail,FirstName,LastName,FullName,UserTypeCode,StatusCode,IsActive,PasswordHash,PasswordSalt,PasswordChangedDateUtc,CreatedByUserId,CreatedDateUtc,IsDeleted)
VALUES(@userId,@tenantId,CONCAT(N'user.',REPLACE(CONVERT(nvarchar(36),@userId),N'-',N'')),@email,UPPER(@email),@firstName,@lastName,CONCAT(@firstName,N' ',@lastName),N'Internal',N'Active',1,@passwordHash,@passwordSalt,SYSUTCDATETIME(),@actorId,SYSUTCDATETIME(),0);
INSERT IAM.UserRole(UserRoleId,TenantId,UserId,RoleId,AssignedByUserId,AssignedDateUtc,EffectiveStartDateUtc,IsActive,IsDeleted,CreatedDateUtc,Source,Reason)
VALUES(NEWID(),@tenantId,@userId,@roleId,@actorId,SYSUTCDATETIME(),SYSUTCDATETIME(),1,0,SYSUTCDATETIME(),N'UserInvitation',N'Invited role accepted');
UPDATE IAM.UserInvitation SET AcceptedDateUtc=SYSUTCDATETIME(),AcceptedUserId=@userId,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@userId WHERE InvitationId=@invitationId AND TenantId=@tenantId;
INSERT Audit.AuditLog(AuditLogId,TenantId,UserId,Action,EntityName,EntityId,CreatedDateUtc) VALUES(NEWID(),@tenantId,@userId,N'User invitation accepted',N'UserInvitation',@invitationId,SYSUTCDATETIME());
""", new { hash = HashToken(request.Token), firstName = request.FirstName.Trim(), lastName = request.LastName.Trim(), passwordHash = password.Hash, passwordSalt = password.Salt }, transaction, cancellationToken: cancellationToken));
        transaction.Commit();
    }
}
