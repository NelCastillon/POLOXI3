using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Communications;
using Ams.Application.Features.Tenants;
using Dapper;

namespace Ams.Infrastructure.Services;

public sealed class TenantOnboardingService(ISqlConnectionFactory connections, IPromotionTransaction transactions, INotificationDeliveryService notifications) : ITenantOnboardingService
{
    public async Task SubmitAsync(SubmitTenantOnboardingRequest request, CancellationToken cancellationToken)
    {
        Validator.ValidateObject(request, new(request), true);
        using var connection = await connections.CreateOpenConnectionAsync(cancellationToken);
        var settings = (await connection.QueryAsync<Setting>(new CommandDefinition("SELECT SettingKey,SettingValue FROM Core.ConfigurationSetting WHERE TenantId IS NULL AND ScopeCode=N'Platform' AND SettingKey IN(N'Onboarding.NotificationTenantId',N'Onboarding.PublicOrigin') AND IsDeleted=0", cancellationToken: cancellationToken))).ToList();
        var ownerValues = settings.Where(s => s.SettingKey == "Onboarding.NotificationTenantId").ToList();
        var originValues = settings.Where(s => s.SettingKey == "Onboarding.PublicOrigin").ToList();
        if (ownerValues.Count != 1 || originValues.Count != 1 || !Guid.TryParse(ownerValues[0].SettingValue, out var owner) || owner == Guid.Empty
            || !Uri.TryCreate(originValues[0].SettingValue, UriKind.Absolute, out var origin) || origin.Scheme != Uri.UriSchemeHttps
            || origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0 || origin.UserInfo.Length != 0)
            throw new ValidationException("Public onboarding is not configured. Contact the platform administrator.");
        var ownerReady = await connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(1) FROM Core.Tenant WHERE TenantId=@Owner AND IsActive=1 AND IsDeleted=0 AND StatusCode=N'Active' AND EXISTS(SELECT 1 FROM Core.NotificationDeliveryProvider WHERE TenantId IS NULL AND ChannelCode=N'Email' AND IsActive=1 AND IsDeleted=0 AND NULLIF(EndpointReference,N'') IS NOT NULL AND NULLIF(SenderAddress,N'') IS NOT NULL)", new { Owner = owner }, cancellationToken: cancellationToken));
        if (ownerReady != 1) throw new ValidationException("Public onboarding mail delivery is unavailable. Contact the platform administrator.");
        var template = await connection.QuerySingleOrDefaultAsync<MailTemplate>(new CommandDefinition("SELECT SubjectTemplate,BodyTemplate FROM Core.NotificationTemplate WHERE TenantId IS NULL AND TemplateCode=N'TENANT_ONBOARDING_VERIFY' AND ChannelCode=N'Email' AND IsActive=1 AND IsDeleted=0", cancellationToken: cancellationToken));
        if (template is null || string.IsNullOrWhiteSpace(template.SubjectTemplate) || !template.BodyTemplate.Contains("{VerificationUrl}", StringComparison.Ordinal))
            throw new ValidationException("Public onboarding verification template is unavailable.");
        var id = Guid.NewGuid();
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var verificationUrl = new Uri(origin, "/signup/verify").AbsoluteUri;
        await transactions.ExecuteAsync(owner, id, async () =>
        {
            using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
            const string sql = """
INSERT Core.TenantOnboardingRequest(RequestId,TenantId,AgencyName,AdministratorName,AdministratorEmail,StatusCode,VerificationHash,VerificationExpiresDateUtc,CreatedDateUtc,IsDeleted)
VALUES(@Id,@Owner,@AgencyName,@AdministratorName,@AdministratorEmail,N'PendingVerification',@Hash,DATEADD(minute,30,SYSUTCDATETIME()),SYSUTCDATETIME(),0);
INSERT Core.TenantOnboardingHistory(HistoryId,TenantId,RequestId,StatusCode,CreatedDateUtc,IsDeleted)
VALUES(NEWID(),@Owner,@Id,N'PendingVerification',SYSUTCDATETIME(),0);
""";
            await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, Owner = owner, AgencyName = request.AgencyName.Trim(), AdministratorName = request.AdministratorName.Trim(), AdministratorEmail = request.AdministratorEmail.Trim(), Hash = HashToken(token) }, cancellationToken: cancellationToken));
            var body = template.BodyTemplate.Replace("{VerificationUrl}", verificationUrl, StringComparison.Ordinal) + $"\n\nVerification code (paste into the verification form): {token}";
            await notifications.QueueEmailAsync(new QueueEmailNotificationRequest(owner, request.AdministratorEmail.Trim(), null, template.SubjectTemplate, body, false, "TENANT_ONBOARDING_VERIFY", "TenantOnboardingRequest", id, $"tenant-onboarding:{id:N}:verify", "Normal", "Onboarding", null, []), cancellationToken);
            return id;
        }, cancellationToken);
    }

    public static byte[] HashToken(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    public async Task<bool> VerifyAsync(string token, CancellationToken cancellationToken)
    {
        if (token.Length != 64 || token.Any(c => !char.IsAsciiHexDigit(c))) return false;
        using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = cn.BeginTransaction();
        const string sql = """
DECLARE @Changed TABLE(RequestId uniqueidentifier,TenantId uniqueidentifier);
UPDATE Core.TenantOnboardingRequest SET StatusCode=N'PendingApproval',VerifiedDateUtc=SYSUTCDATETIME(),ModifiedDateUtc=SYSUTCDATETIME()
OUTPUT inserted.RequestId,inserted.TenantId INTO @Changed
WHERE VerificationHash=@Hash AND StatusCode=N'PendingVerification' AND VerificationExpiresDateUtc>SYSUTCDATETIME() AND VerifiedDateUtc IS NULL AND IsDeleted=0;
INSERT Core.TenantOnboardingHistory(HistoryId,TenantId,RequestId,StatusCode,CreatedDateUtc,IsDeleted)
SELECT NEWID(),TenantId,RequestId,N'PendingApproval',SYSUTCDATETIME(),0 FROM @Changed;
SELECT COUNT(1) FROM @Changed;
""";
        var changed = await cn.ExecuteScalarAsync<int>(new CommandDefinition(sql, new { Hash = HashToken(token.ToUpperInvariant()) }, transaction, cancellationToken: cancellationToken));
        transaction.Commit();
        return changed == 1;
    }

    public async Task<IReadOnlyList<TenantOnboardingRequestDto>> GetRequestsAsync(CancellationToken cancellationToken)
    {
        using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
        return (await cn.QueryAsync<TenantOnboardingRequestDto>(new CommandDefinition("SELECT TOP(200) RequestId,AgencyName,AdministratorName,AdministratorEmail,StatusCode,CreatedDateUtc,VerifiedDateUtc,ReviewedDateUtc,ReviewNotes,ProvisionedTenantId FROM Core.TenantOnboardingRequest WHERE IsDeleted=0 ORDER BY CreatedDateUtc DESC,RequestId DESC", cancellationToken: cancellationToken))).AsList();
    }

    public async Task ReviewAsync(Guid requestId, ReviewTenantOnboardingRequest request, Guid actorId, CancellationToken cancellationToken)
    {
        Validator.ValidateObject(request, new(request), true);
        if (actorId == Guid.Empty) throw new ValidationException("An authenticated platform reviewer is required.");
        using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = cn.BeginTransaction();
        const string sql = """
DECLARE @Changed TABLE(RequestId uniqueidentifier,TenantId uniqueidentifier);
UPDATE Core.TenantOnboardingRequest SET StatusCode=@Status,ReviewedDateUtc=SYSUTCDATETIME(),ReviewNotes=@Notes,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@Actor
OUTPUT inserted.RequestId,inserted.TenantId INTO @Changed
WHERE RequestId=@Id AND StatusCode=N'PendingApproval' AND VerifiedDateUtc IS NOT NULL AND IsDeleted=0;
INSERT Core.TenantOnboardingHistory(HistoryId,TenantId,RequestId,StatusCode,Notes,CreatedDateUtc,CreatedByUserId,IsDeleted)
SELECT NEWID(),TenantId,RequestId,@Status,@Notes,SYSUTCDATETIME(),@Actor,0 FROM @Changed;
SELECT COUNT(1) FROM @Changed;
""";
        var changed = await cn.ExecuteScalarAsync<int>(new CommandDefinition(sql, new { Id = requestId, Status = request.Approve ? "Approved" : "Rejected", Notes = request.Notes.Trim(), Actor = actorId }, transaction, cancellationToken: cancellationToken));
        if (changed != 1) throw new ValidationException("Request must be email-verified and awaiting review. It may already have been reviewed.");
        if (request.Approve)
            await cn.ExecuteScalarAsync<Guid>(new CommandDefinition(RegistryHandoffSql, new { Id = requestId, Actor = actorId }, transaction, cancellationToken: cancellationToken));
        transaction.Commit();
    }

    public async Task<Guid> CompleteRegistryAsync(Guid requestId, Guid actorId, CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty) throw new ValidationException("An authenticated platform reviewer is required.");
        using var cn = await connections.CreateOpenConnectionAsync(cancellationToken);
        using var tx = cn.BeginTransaction(System.Data.IsolationLevel.Serializable);
        var id = await cn.ExecuteScalarAsync<Guid>(new CommandDefinition(RegistryHandoffSql, new { Id = requestId, Actor = actorId }, tx, cancellationToken: cancellationToken));
        tx.Commit();
        return id;
    }

    private const string RegistryHandoffSql = """
DECLARE @Tenant uniqueidentifier, @Owner uniqueidentifier, @Agency nvarchar(200);
SELECT @Tenant=ProvisionedTenantId,@Owner=TenantId,@Agency=AgencyName
FROM Core.TenantOnboardingRequest WITH(UPDLOCK,HOLDLOCK)
WHERE RequestId=@Id AND StatusCode=N'Approved' AND VerifiedDateUtc IS NOT NULL AND IsDeleted=0;
IF @Agency IS NULL THROW 51000, 'An approved email-verified onboarding request is required.', 1;
IF @Tenant IS NULL
BEGIN
    SET @Tenant=NEWID();
    INSERT Core.Tenant(TenantId,TenantCode,TenantName,StatusCode,IsActive,CreatedByUserId,DefaultCurrencyCode,DefaultCountryCode,DefaultTimeZoneId,Locale,CurrencyCode,TimeZoneId)
    SELECT @Tenant,N'ONB-'+REPLACE(CONVERT(nvarchar(36),@Id),N'-',N''),@Agency,N'Provisioning',0,@Actor,
        DefaultCurrencyCode,DefaultCountryCode,DefaultTimeZoneId,Locale,CurrencyCode,TimeZoneId
    FROM Core.Tenant WHERE TenantId=@Owner AND IsDeleted=0;
    IF @@ROWCOUNT<>1 THROW 51000, 'Onboarding owner configuration is unavailable.', 1;
    UPDATE Core.TenantOnboardingRequest SET ProvisionedTenantId=@Tenant,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@Actor WHERE RequestId=@Id;
    INSERT Core.TenantOnboardingHistory(HistoryId,TenantId,RequestId,StatusCode,Notes,CreatedDateUtc,CreatedByUserId,IsDeleted)
    VALUES(NEWID(),@Owner,@Id,N'Approved',N'Linked inactive Provisioning tenant in registry. Administrator setup and activation remain required.',SYSUTCDATETIME(),@Actor,0);
    INSERT Audit.AuditLog(TenantId,EntityName,EntityId,EventTypeCode,ActionName,PerformedByUserId)
    VALUES(@Tenant,N'Tenant',@Tenant,N'Created',N'Created Provisioning tenant from approved onboarding',@Actor);
END;
SELECT @Tenant;
""";

    private sealed record Setting(string SettingKey, string? SettingValue);
    private sealed record MailTemplate(string? SubjectTemplate, string BodyTemplate);
}
