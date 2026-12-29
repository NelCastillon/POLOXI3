using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Ams.Application;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Communications;
using Ams.Application.Features.Tenants;
using Dapper;

namespace Ams.Infrastructure.Services;

public sealed class TenantProvisioningService(ISqlConnectionFactory connections, IPromotionTransaction transactions,
    INotificationDeliveryService notifications) : ITenantProvisioningService
{
    public static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token.ToUpperInvariant())));

    public async Task<IReadOnlyList<TenantAdministratorInvitationDto>> GetInvitationsAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
        return (await cn.QueryAsync<TenantAdministratorInvitationDto>(new CommandDefinition("""
SELECT i.InvitationId,i.TenantId,r.AdministratorEmail,i.ExpiresDateUtc,i.AcceptedDateUtc,i.RevokedDateUtc,n.DeliveryStatus
FROM Core.TenantAdministratorInvitation i JOIN Core.TenantOnboardingRequest r ON r.RequestId=i.RequestId AND r.ProvisionedTenantId=i.TenantId
LEFT JOIN Core.Notification n ON n.NotificationId=i.NotificationId AND n.TenantId=r.TenantId
WHERE i.TenantId=@tenantId AND i.IsDeleted=0 ORDER BY i.CreatedDateUtc DESC;
""", new { tenantId }, cancellationToken: cancellationToken))).AsList();
    }

    public async Task IssueAsync(Guid tenantId, Guid actorId, CancellationToken cancellationToken)
    {
        RequireActor(actorId);
        await transactions.ExecuteAsync(tenantId, tenantId, async () =>
        {
            using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
            var applicant = await cn.QuerySingleOrDefaultAsync<Applicant>(new CommandDefinition("""
SELECT r.RequestId,r.TenantId,r.AdministratorName,r.AdministratorEmail FROM Core.TenantOnboardingRequest r WITH(UPDLOCK,HOLDLOCK)
JOIN Core.Tenant t WITH(UPDLOCK,HOLDLOCK) ON t.TenantId=r.ProvisionedTenantId
WHERE t.TenantId=@tenantId AND t.StatusCode=N'Provisioning' AND t.IsActive=0 AND t.IsDeleted=0
AND r.StatusCode=N'Approved' AND r.VerifiedDateUtc IS NOT NULL AND r.IsDeleted=0;
""", new { tenantId }, cancellationToken: cancellationToken));
            if (applicant is null) throw new ValidationException("An approved, verified request linked to an inactive Provisioning tenant is required.");
            var originText = await cn.QuerySingleOrDefaultAsync<string>(new CommandDefinition("SELECT SettingValue FROM Core.ConfigurationSetting WHERE TenantId IS NULL AND ScopeCode=N'Platform' AND SettingKey=N'Onboarding.PublicOrigin' AND IsDeleted=0", cancellationToken: cancellationToken));
            if (!Uri.TryCreate(originText, UriKind.Absolute, out var origin) || origin.Scheme != "https" || origin.AbsolutePath != "/" || origin.UserInfo.Length != 0 || origin.Query.Length != 0 || origin.Fragment.Length != 0)
                throw new ValidationException("A secure public onboarding origin must be configured.");
            var provider = await cn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(1) FROM Core.NotificationDeliveryProvider WHERE TenantId IS NULL AND ChannelCode=N'Email' AND IsActive=1 AND IsDeleted=0 AND NULLIF(EndpointReference,N'') IS NOT NULL AND NULLIF(SenderAddress,N'') IS NOT NULL", cancellationToken: cancellationToken));
            if (provider == 0) throw new ValidationException("Platform email delivery is not configured.");
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var id = Guid.NewGuid();
            await cn.ExecuteAsync(new CommandDefinition("""
IF EXISTS(SELECT 1 FROM Core.TenantAdministratorInvitation WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND AcceptedDateUtc IS NOT NULL AND IsDeleted=0)
    THROW 51000,'Administrator invitation has already been accepted.',1;
UPDATE Core.TenantAdministratorInvitation SET RevokedDateUtc=SYSUTCDATETIME(),ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@actorId
WHERE TenantId=@tenantId AND AcceptedDateUtc IS NULL AND RevokedDateUtc IS NULL AND IsDeleted=0;
INSERT Core.TenantAdministratorInvitation(InvitationId,TenantId,RequestId,TokenHash,ExpiresDateUtc,CreatedByUserId)
VALUES(@id,@tenantId,@RequestId,@hash,DATEADD(hour,24,SYSUTCDATETIME()),@actorId);
""", new { tenantId, actorId, id, applicant.RequestId, hash = HashToken(token) }, cancellationToken: cancellationToken));
            // Keep the secret in the URL fragment rather than server/proxy query logs.
            var url = new Uri(origin, "/signup/accept").AbsoluteUri + "#" + token;
            var notificationId = await notifications.QueueEmailAsync(new QueueEmailNotificationRequest(applicant.TenantId, applicant.AdministratorEmail, null,
                "AgencyBinder administrator invitation", $"Your approved agency administrator invitation is ready. Open {url}\nThis invitation expires in 24 hours and can be used once. Accepting sets your password; the platform administrator must complete readiness checks and activate your agency before login is available.", false,
                null, "TenantAdministratorInvitation", id, $"tenant-administrator:{id:N}", "Normal", "Onboarding", actorId, []), cancellationToken);
            await cn.ExecuteAsync(new CommandDefinition("UPDATE Core.TenantAdministratorInvitation SET NotificationId=@notificationId WHERE InvitationId=@id", new { notificationId, id }, cancellationToken: cancellationToken));
            await AuditAsync(cn, tenantId, actorId, "Administrator invitation queued", cancellationToken);
            return id;
        }, cancellationToken);
    }

    public async Task RevokeAsync(Guid tenantId, Guid invitationId, Guid actorId, CancellationToken cancellationToken)
    {
        RequireActor(actorId);
        await transactions.ExecuteAsync(tenantId, tenantId, async () =>
        {
            using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
            var count = await cn.ExecuteAsync(new CommandDefinition("UPDATE Core.TenantAdministratorInvitation SET RevokedDateUtc=SYSUTCDATETIME(),ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@actorId WHERE TenantId=@tenantId AND InvitationId=@invitationId AND AcceptedDateUtc IS NULL AND RevokedDateUtc IS NULL AND IsDeleted=0", new { tenantId, invitationId, actorId }, cancellationToken: cancellationToken));
            if (count != 1) throw new ValidationException("Invitation is unavailable or has already been accepted/revoked.");
            await AuditAsync(cn, tenantId, actorId, "Administrator invitation revoked", cancellationToken);
            return true;
        }, cancellationToken);
    }

    public async Task AcceptAsync(AcceptTenantAdministratorInvitationRequest request, CancellationToken cancellationToken)
    {
        Validator.ValidateObject(request, new(request), true);
        var credentials = AuthenticationPassword.Create(request.Password);
        using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
        using var tx = cn.BeginTransaction(System.Data.IsolationLevel.Serializable);
        await cn.ExecuteAsync(new CommandDefinition(AcceptanceSql, new { hash = HashToken(request.Token), passwordHash = credentials.Hash, passwordSalt = credentials.Salt }, tx, cancellationToken: cancellationToken));
        tx.Commit();
    }

    internal const string AcceptanceSql = """
DECLARE @Tenant uniqueidentifier,@Invitation uniqueidentifier,@Name nvarchar(300),@Email nvarchar(254),@Actor uniqueidentifier,@Branch uniqueidentifier,@Role uniqueidentifier,@User uniqueidentifier=NEWID();
SELECT @Tenant=i.TenantId,@Invitation=i.InvitationId,@Actor=i.CreatedByUserId,@Name=r.AdministratorName,@Email=r.AdministratorEmail
FROM Core.TenantAdministratorInvitation i WITH(UPDLOCK,HOLDLOCK)
JOIN Core.TenantOnboardingRequest r ON r.RequestId=i.RequestId AND r.ProvisionedTenantId=i.TenantId
JOIN Core.Tenant t WITH(UPDLOCK,HOLDLOCK) ON t.TenantId=i.TenantId
WHERE i.TokenHash=@hash AND i.IsDeleted=0 AND i.AcceptedDateUtc IS NULL AND i.RevokedDateUtc IS NULL AND i.ExpiresDateUtc>SYSUTCDATETIME()
AND r.StatusCode=N'Approved' AND r.VerifiedDateUtc IS NOT NULL AND r.IsDeleted=0 AND t.StatusCode=N'Provisioning' AND t.IsActive=0 AND t.IsDeleted=0;
IF @Invitation IS NULL THROW 51000,'Invitation is invalid, expired, revoked or already used.',1;
SELECT @Role=RoleId FROM IAM.Role WHERE TenantId=@Tenant AND RoleCode=N'TENANT_ADMIN' AND IsActive=1 AND IsDeleted=0;
SELECT TOP(1) @Branch=b.BranchId FROM Agency.Branch b JOIN Core.Branch c ON c.BranchId=b.BranchId AND c.TenantId=b.TenantId
WHERE b.TenantId=@Tenant AND b.IsActive=1 AND b.IsDeleted=0 AND c.IsActive=1 AND c.IsDeleted=0 ORDER BY b.IsHeadquarters DESC,b.BranchId;
IF @Role IS NULL OR @Branch IS NULL THROW 51000,'Agency setup must be completed before accepting this invitation. Contact the platform administrator.',1;
IF EXISTS(SELECT 1 FROM IAM.[User] WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@Tenant AND (LOWER(Email)=LOWER(@Email) OR LOWER(UserName)=LOWER(@Email)))
    THROW 51000,'An account already exists. Contact the platform administrator.',1;
DECLARE @First nvarchar(100)=LEFT(@Name,CASE WHEN CHARINDEX(N' ',@Name)>0 THEN CHARINDEX(N' ',@Name)-1 ELSE LEN(@Name) END),@Last nvarchar(100)=LEFT(CASE WHEN CHARINDEX(N' ',@Name)>0 THEN SUBSTRING(@Name,CHARINDEX(N' ',@Name)+1,300) ELSE N'' END,100);
INSERT IAM.[User](UserId,TenantId,BranchId,UserTypeCode,UserName,Email,FirstName,LastName,FullName,DisplayName,StatusCode,IsActive,PasswordHash,PasswordSalt,PasswordChangedDateUtc,CreatedByUserId,IsDeleted)
VALUES(@User,@Tenant,@Branch,N'Internal',CASE WHEN LEN(@Email)<=100 THEN @Email ELSE CONVERT(nvarchar(36),@User) END,@Email,@First,@Last,@Name,LEFT(@Name,200),N'Active',1,@passwordHash,@passwordSalt,SYSUTCDATETIME(),@Actor,0);
INSERT IAM.UserRole(UserRoleId,TenantId,UserId,RoleId,AssignedByUserId,EffectiveStartDateUtc,IsActive,Source,Reason,ScopeTypeCode,ScopeValue,CreatedDateUtc,IsDeleted)
VALUES(NEWID(),@Tenant,@User,@Role,@Actor,SYSUTCDATETIME(),1,N'AdministratorInvitation',N'Accepted verified onboarding invitation',N'Tenant',CONVERT(nvarchar(36),@Tenant),SYSUTCDATETIME(),0);
UPDATE Core.TenantAdministratorInvitation SET AcceptedDateUtc=SYSUTCDATETIME(),AcceptedUserId=@User,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@User WHERE InvitationId=@Invitation;
INSERT Audit.AuditLog(TenantId,EntityName,EntityId,EventTypeCode,ActionName,PerformedByUserId) VALUES(@Tenant,N'Tenant',@Tenant,N'Update',N'Administrator invitation accepted; activation required',@User);
""";

    public async Task SetupAsync(Guid tenantId, TenantProvisioningSetupRequest request, Guid actorId, CancellationToken cancellationToken)
    {
        RequireActor(actorId);
        Validator.ValidateObject(request, new(request), true);
        if (request.SourceTenantId == Guid.Empty || request.SourceTenantId == tenantId) throw new ValidationException("Select a different authoritative source tenant.");
        await transactions.ExecuteAsync(tenantId, tenantId, async () =>
        {
            using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
            var eligible = await cn.ExecuteScalarAsync<int>(new CommandDefinition("""
SELECT COUNT(1) FROM Core.Tenant WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND StatusCode=N'Provisioning' AND IsActive=0 AND IsDeleted=0
AND EXISTS(SELECT 1 FROM Core.TenantOnboardingRequest WHERE ProvisionedTenantId=@tenantId AND StatusCode=N'Approved' AND IsDeleted=0)
AND EXISTS(SELECT 1 FROM Core.Tenant WHERE TenantId=@SourceTenantId AND StatusCode=N'Active' AND IsActive=1 AND IsDeleted=0);
""", new { tenantId, request.SourceTenantId }, cancellationToken: cancellationToken));
            if (eligible != 1) throw new ValidationException("Approved provisioning tenant and active configuration source are required.");
            var existing = await cn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(1) FROM Agency.Profile WHERE TenantId=@tenantId AND IsDeleted=0", new { tenantId }, cancellationToken: cancellationToken));
            if (existing != 0) throw new ValidationException("Agency setup already exists. Refresh readiness; use agency configuration pages for subsequent edits.");
            var maps = new Dictionary<string, Dictionary<Guid, Guid>>();
            await CopyAsync(cn, "Agency.LineOfBusiness", "LobId", tenantId, request.SourceTenantId, actorId, maps, [], cancellationToken);
            await CopyAsync(cn, "Policy.CoverageType", "CoverageTypeId", tenantId, request.SourceTenantId, actorId, maps, [], cancellationToken);
            await CopyAsync(cn, "Policy.PolicyCoverageDetailTemplate", "TemplateId", tenantId, request.SourceTenantId, actorId, maps, [("CoverageTypeId", "Policy.CoverageType")], cancellationToken);
            await CopyAsync(cn, "Submissions.IntakeCoverageDefinition", "IntakeCoverageDefinitionId", tenantId, request.SourceTenantId, actorId, maps, [("CoverageTypeId", "Policy.CoverageType"),("TemplateId", "Policy.PolicyCoverageDetailTemplate"),("LobId", "Agency.LineOfBusiness")], cancellationToken);
            await CopyAsync(cn, "DMS.DocumentKind", "DocumentKindId", tenantId, request.SourceTenantId, actorId, maps, [], cancellationToken);
            await CopyAsync(cn, "DMS.DocumentCategory", "DocumentCategoryId", tenantId, request.SourceTenantId, actorId, maps, [("DocumentKindId", "DMS.DocumentKind")], cancellationToken);
            await CopyAsync(cn, "DMS.DocumentGroup", "DocumentGroupId", tenantId, request.SourceTenantId, actorId, maps, [("DocumentKindId", "DMS.DocumentKind"),("CategoryId", "DMS.DocumentCategory")], cancellationToken);
            await cn.ExecuteAsync(new CommandDefinition(SetupSql, new { tenantId, actorId, request.SourceTenantId, request.LegalName, request.ContactFirstName, request.ContactLastName, request.ContactEmail, request.ContactPhone, request.StreetAddress, request.City, request.State, request.ZipCode, request.BranchCode, request.BranchName }, cancellationToken: cancellationToken));
            await AuditAsync(cn, tenantId, actorId, "Agency setup completed from selected reference configuration", cancellationToken);
            return true;
        }, cancellationToken);
    }

    private static async Task CopyAsync(System.Data.IDbConnection cn, string table, string key, Guid tenantId, Guid source,
        Guid actor, Dictionary<string, Dictionary<Guid, Guid>> maps, (string Column, string Table)[] foreignKeys, CancellationToken ct)
    {
        if (await cn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(1) FROM {table} WHERE TenantId=@tenantId", new { tenantId }, cancellationToken: ct)) != 0)
            throw new ValidationException($"Existing {table} configuration must be reviewed before initialization.");
        var rows = await cn.QueryAsync(new CommandDefinition($"SELECT * FROM {table} WITH(HOLDLOCK) WHERE TenantId=@source AND IsActive=1 AND IsDeleted=0", new { source }, cancellationToken: ct));
        var map = maps[table] = new();
        foreach (IDictionary<string, object> row in rows)
        {
            var data = new Dictionary<string, object>(row);
            var id = Guid.NewGuid(); map[(Guid)data[key]] = id; data[key] = id; data["TenantId"] = tenantId;
            foreach (var fk in foreignKeys)
                if (data[fk.Column] is Guid oldId)
                    data[fk.Column] = maps[fk.Table].TryGetValue(oldId, out var newId) ? newId : throw new ValidationException($"Source {table} has missing or inactive {fk.Column} configuration.");
            data["CreatedDateUtc"] = DateTime.UtcNow;
            if (data.ContainsKey("CreatedByUserId")) data["CreatedByUserId"] = actor;
            if (data.ContainsKey("ModifiedDateUtc")) data["ModifiedDateUtc"] = null!;
            if (data.ContainsKey("ModifiedByUserId")) data["ModifiedByUserId"] = null!;
            var parameters = new DynamicParameters(); foreach (var item in data) parameters.Add(item.Key, item.Value);
            await cn.ExecuteAsync(new CommandDefinition($"INSERT {table}({string.Join(',', data.Keys.Select(k => $"[{k}]"))}) VALUES({string.Join(',', data.Keys.Select(k => $"@{k}"))})", parameters, cancellationToken: ct));
        }
        if (map.Count == 0) throw new ValidationException($"Source tenant has no active {table} configuration.");
    }

    private const string SetupSql = """
DECLARE @Role uniqueidentifier=NEWID(),@SourceRole uniqueidentifier;
SELECT @SourceRole=RoleId FROM IAM.Role WHERE RoleCode=N'TENANT_ADMIN' AND TenantId=@SourceTenantId AND IsActive=1 AND IsDeleted=0;
IF @SourceRole IS NULL THROW 51000,'Source tenant administrator role is missing.',1;
IF EXISTS(SELECT 1 FROM IAM.Role WHERE TenantId=@tenantId AND RoleCode=N'TENANT_ADMIN') THROW 51000,'Tenant administrator role already exists; review existing setup.',1;
INSERT IAM.Role(RoleId,TenantId,RoleCode,RoleName,IsActive,CreatedByUserId,IsDeleted)
SELECT @Role,@tenantId,RoleCode,RoleName,1,@actorId,0 FROM IAM.Role WHERE RoleId=@SourceRole;
INSERT IAM.RolePermission(RolePermissionId,RoleId,PermissionId,PermissionCode,IsAllowed,TenantId,CreatedByUserId,CreatedDateUtc,IsDeleted)
SELECT NEWID(),@Role,PermissionId,PermissionCode,IsAllowed,@tenantId,@actorId,SYSUTCDATETIME(),0 FROM IAM.RolePermission WHERE RoleId=@SourceRole AND IsDeleted=0;
INSERT Agency.Profile(TenantId,LegalName,ContactFirstName,ContactLastName,ContactEmail,ContactPhone,StreetAddress,City,State,ZipCode,CreatedByUserId)
VALUES(@tenantId,@LegalName,@ContactFirstName,@ContactLastName,@ContactEmail,@ContactPhone,@StreetAddress,@City,@State,@ZipCode,@actorId);
INSERT Agency.AgencyProfile(TenantId,DbaName,Email,Phone,AddressLine1,City,StateProvince,PostalCode)
VALUES(@tenantId,@LegalName,@ContactEmail,@ContactPhone,@StreetAddress,@City,@State,@ZipCode);
DECLARE @Company uniqueidentifier=NEWID(),@Branch uniqueidentifier=NEWID();
INSERT Core.Company(CompanyId,TenantId,CompanyCode,CompanyName,CountryCode,CurrencyCode,CreatedByUserId)
SELECT @Company,@tenantId,TenantCode,LEFT(@LegalName,200),DefaultCountryCode,DefaultCurrencyCode,@actorId FROM Core.Tenant WHERE TenantId=@tenantId;
INSERT Core.Branch(BranchId,TenantId,CompanyId,BranchCode,BranchName,TimeZoneId,CountryCode,City,StateProvince,CreatedByUserId)
SELECT @Branch,@tenantId,@Company,@BranchCode,LEFT(@BranchName,200),DefaultTimeZoneId,DefaultCountryCode,@City,@State,@actorId FROM Core.Tenant WHERE TenantId=@tenantId;
INSERT Agency.Branch(BranchId,TenantId,BranchCode,BranchName,StreetAddress,City,State,ZipCode,Email,Phone,IsActive,IsHeadquarters,CreatedByUserId)
VALUES(@Branch,@tenantId,@BranchCode,@BranchName,@StreetAddress,@City,@State,@ZipCode,@ContactEmail,@ContactPhone,1,1,@actorId);
EXEC Submissions.EnsureTenantBindWorkflowConfiguration @TenantId=@tenantId;
""";

    private static void RequireActor(Guid actor) { if (actor == Guid.Empty) throw new ValidationException("Authenticated platform administrator is required."); }
    private static Task AuditAsync(System.Data.IDbConnection cn, Guid tenantId, Guid actor, string action, CancellationToken ct) =>
        cn.ExecuteAsync(new CommandDefinition("INSERT Audit.AuditLog(TenantId,EntityName,EntityId,EventTypeCode,ActionName,PerformedByUserId) VALUES(@tenantId,N'Tenant',@tenantId,N'Update',@action,@actor)", new { tenantId, actor, action }, cancellationToken: ct));
    private sealed record Applicant(Guid RequestId, Guid TenantId, string AdministratorName, string AdministratorEmail);
}
