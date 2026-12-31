using System.Text.Json;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Api.Security;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize(Policy = "PortalAdministration")]
[Route("api/portal-admin")]
public sealed class PortalAdminController : ControllerBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ISqlConnectionFactory _connectionFactory;

    public PortalAdminController(ISqlConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    [HttpGet("records")]
    public async Task<IActionResult> SearchRecords([FromQuery] Guid tenantId, [FromQuery] string kind, [FromQuery] string? searchTerm, CancellationToken ct)
    {
        const string sql = @"
SELECT PortalAdminRecordId, TenantId, Kind, Code, Name, Status, JsonData, CreatedDateUtc, ModifiedDateUtc
FROM Portal.AdminRecord
WHERE TenantId = @TenantId AND Kind = @Kind AND IsDeleted = 0
  AND (@SearchTerm IS NULL OR @SearchTerm = '' OR Name LIKE '%' + @SearchTerm + '%' OR Code LIKE '%' + @SearchTerm + '%' OR JsonData LIKE '%' + @SearchTerm + '%')
ORDER BY CreatedDateUtc DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var items = (await cn.QueryAsync<PortalAdminRecordDto>(new CommandDefinition(sql, new { TenantId = tenantId, Kind = kind, SearchTerm = searchTerm }, cancellationToken: ct))).AsList();
        return Ok(new PagedResult<PortalAdminRecordDto> { Items = items, TotalCount = items.Count, PageNumber = 1, PageSize = items.Count });
    }

    [HttpGet("users")]
    public async Task<IActionResult> GetUsers([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken ct)
    {
        return Ok(await ReadJsonRecordsAsync<PortalAdminUserDto>(tenantId, "PortalUser", searchTerm, ct));
    }

    [HttpGet("requests")]
    public async Task<IActionResult> GetRequests([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken ct)
    {
        return Ok(await ReadJsonRecordsAsync<PortalAdminRequestDto>(tenantId, "SelfServiceRequest", searchTerm, ct));
    }

    [HttpGet("documents")]
    public async Task<IActionResult> GetDocuments([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken ct)
    {
        return Ok(await ReadJsonRecordsAsync<PortalAdminDocumentDto>(tenantId, "PortalDocument", searchTerm, ct));
    }

    [HttpGet("activity")]
    public async Task<IActionResult> GetActivity([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken ct)
    {
        const string sql = @"
SELECT ActivityEventId AS Id,
       TenantId,
       EventNumber,
       OccurredAtUtc,
       UserName,
       UserEmail,
       AccountName,
       EventType,
       Category,
       Severity,
       Status,
       Detail,
       WorkflowImpact,
       RecommendedAction,
       AssignedTo,
       IpAddress,
       Device,
       Location,
       RiskScore,
       DurationSeconds,
       RequiresReview,
       ReviewedDateUtc,
       ReviewedBy,
       CreatedDateUtc,
       ModifiedDateUtc
FROM Portal.ActivityEvent
WHERE TenantId = @TenantId AND IsDeleted = 0
  AND (@SearchTerm IS NULL OR @SearchTerm = '' OR UserName LIKE '%' + @SearchTerm + '%' OR UserEmail LIKE '%' + @SearchTerm + '%' OR AccountName LIKE '%' + @SearchTerm + '%' OR EventType LIKE '%' + @SearchTerm + '%' OR Detail LIKE '%' + @SearchTerm + '%')
ORDER BY OccurredAtUtc DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var items = (await cn.QueryAsync<PortalActivityEventDto>(new CommandDefinition(sql, new { TenantId = tenantId, SearchTerm = searchTerm }, cancellationToken: ct))).AsList();
        return Ok(new PagedResult<PortalActivityEventDto> { Items = items, TotalCount = items.Count, PageNumber = 1, PageSize = items.Count });
    }

    [HttpGet("mobile-installs")]
    public async Task<IActionResult> GetMobileInstalls([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken ct)
    {
        const string sql = @"
SELECT MobileInstallId AS Id,
       TenantId,
       InstallNumber,
       AccountName,
       UserName,
       UserEmail,
       Platform,
       DeviceModel,
       AppVersion,
       OsVersion,
       Status,
       ComplianceStatus,
       RiskLevel,
       EnrollmentType,
       LastIpAddress,
       LastLocation,
       PushTokenStatus,
       RecommendedAction,
       InstalledDateUtc,
       LastSeenDateUtc,
       LastPushDateUtc,
       Sessions30d,
       DocumentsViewed30d,
       RequestsSubmitted30d,
       PushesSent30d,
       BiometricEnabled,
       MfaVerified,
       OfflineAccessEnabled,
       UpdateRequired,
       TrustedDevice,
       CreatedDateUtc,
       ModifiedDateUtc
FROM Portal.MobileInstall
WHERE TenantId = @TenantId AND IsDeleted = 0
  AND (@SearchTerm IS NULL OR @SearchTerm = ''
       OR InstallNumber LIKE '%' + @SearchTerm + '%'
       OR AccountName LIKE '%' + @SearchTerm + '%'
       OR UserName LIKE '%' + @SearchTerm + '%'
       OR UserEmail LIKE '%' + @SearchTerm + '%'
       OR Platform LIKE '%' + @SearchTerm + '%'
       OR DeviceModel LIKE '%' + @SearchTerm + '%'
       OR Status LIKE '%' + @SearchTerm + '%'
       OR ComplianceStatus LIKE '%' + @SearchTerm + '%')
ORDER BY CASE RiskLevel WHEN N'Critical' THEN 0 WHEN N'High' THEN 1 WHEN N'Medium' THEN 2 ELSE 3 END,
         CASE WHEN UpdateRequired = 1 THEN 0 ELSE 1 END,
         LastSeenDateUtc DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var items = (await cn.QueryAsync<PortalMobileInstallDto>(new CommandDefinition(sql, new { TenantId = tenantId, SearchTerm = searchTerm }, cancellationToken: ct))).AsList();
        return Ok(new PagedResult<PortalMobileInstallDto> { Items = items, TotalCount = items.Count, PageNumber = 1, PageSize = items.Count });
    }

    [HttpPost("mobile-installs/{id:guid}/status")]
    public async Task<IActionResult> UpdateMobileInstallStatus(Guid id, [FromBody] UpdatePortalMobileInstallRequest request, CancellationToken ct)
    {
        const string sql = @"
UPDATE Portal.MobileInstall
SET Status = @Status,
    ComplianceStatus = @ComplianceStatus,
    RiskLevel = @RiskLevel,
    RecommendedAction = @RecommendedAction,
    UpdateRequired = @UpdateRequired,
    TrustedDevice = @TrustedDevice,
    LastPushDateUtc = CASE WHEN @UpdateRequired = 1 THEN SYSUTCDATETIME() ELSE LastPushDateUtc END,
    ModifiedDateUtc = SYSUTCDATETIME()
WHERE MobileInstallId = @Id AND TenantId = @TenantId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var affected = await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.Status, request.ComplianceStatus, request.RiskLevel, request.RecommendedAction, request.UpdateRequired, request.TrustedDevice }, cancellationToken: ct));
        return affected == 0 ? NotFound() : NoContent();
    }

    [HttpGet("api-usage")]
    public async Task<IActionResult> GetApiUsage([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken ct)
    {
        const string sql = @"
SELECT ApiUsageId AS Id,
       TenantId,
       EndpointCode,
       EndpointName,
       Method,
       Route,
       IntegrationName,
       ApiKeyName,
       Status,
       HealthStatus,
       Priority,
       Owner,
       Detail,
       RecommendedAction,
       LastCallUtc,
       Calls30d,
       SuccessCount30d,
       WarningCount30d,
       ErrorCount30d,
       AvgLatencyMs,
       P95LatencyMs,
       RateLimitPerMinute,
       QuotaUsedPercent,
       WebhookDeliveries30d,
       RetryCount30d,
       RequiresReview,
       ReviewedDateUtc,
       CreatedDateUtc,
       ModifiedDateUtc
FROM Portal.ApiUsage
WHERE TenantId = @TenantId AND IsDeleted = 0
  AND (@SearchTerm IS NULL OR @SearchTerm = ''
       OR EndpointCode LIKE '%' + @SearchTerm + '%'
       OR EndpointName LIKE '%' + @SearchTerm + '%'
       OR Route LIKE '%' + @SearchTerm + '%'
       OR IntegrationName LIKE '%' + @SearchTerm + '%'
       OR ApiKeyName LIKE '%' + @SearchTerm + '%'
       OR Status LIKE '%' + @SearchTerm + '%'
       OR HealthStatus LIKE '%' + @SearchTerm + '%'
       OR Detail LIKE '%' + @SearchTerm + '%')
ORDER BY CASE WHEN RequiresReview = 1 THEN 0 ELSE 1 END,
         CASE Priority WHEN N'Critical' THEN 0 WHEN N'High' THEN 1 WHEN N'Normal' THEN 2 ELSE 3 END,
         QuotaUsedPercent DESC,
         ErrorCount30d DESC,
         LastCallUtc DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var items = (await cn.QueryAsync<PortalApiUsageDto>(new CommandDefinition(sql, new { TenantId = tenantId, SearchTerm = searchTerm }, cancellationToken: ct))).AsList();
        return Ok(new PagedResult<PortalApiUsageDto> { Items = items, TotalCount = items.Count, PageNumber = 1, PageSize = items.Count });
    }

    [HttpPost("api-usage/{id:guid}/status")]
    public async Task<IActionResult> UpdateApiUsageStatus(Guid id, [FromBody] UpdatePortalApiUsageRequest request, CancellationToken ct)
    {
        const string sql = @"
UPDATE Portal.ApiUsage
SET Status = @Status,
    HealthStatus = @HealthStatus,
    Priority = @Priority,
    Owner = @Owner,
    RecommendedAction = @RecommendedAction,
    RequiresReview = @RequiresReview,
    ReviewedDateUtc = CASE WHEN @RequiresReview = 0 THEN SYSUTCDATETIME() ELSE ReviewedDateUtc END,
    ModifiedDateUtc = SYSUTCDATETIME()
WHERE ApiUsageId = @Id AND TenantId = @TenantId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var affected = await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.Status, request.HealthStatus, request.Priority, request.Owner, request.RecommendedAction, request.RequiresReview }, cancellationToken: ct));
        return affected == 0 ? NotFound() : NoContent();
    }

    [HttpPost("activity/{id:guid}/status")]
    public async Task<IActionResult> UpdateActivityStatus(Guid id, [FromBody] UpdatePortalActivityEventRequest request, CancellationToken ct)
    {
        const string sql = @"
UPDATE Portal.ActivityEvent
SET Status = @Status,
    AssignedTo = COALESCE(NULLIF(@AssignedTo, N''), AssignedTo),
    RecommendedAction = COALESCE(NULLIF(@RecommendedAction, N''), RecommendedAction),
    RequiresReview = @RequiresReview,
    ReviewedDateUtc = CASE WHEN @Status IN (N'Reviewed', N'Acknowledged', N'Resolved') THEN SYSUTCDATETIME() ELSE ReviewedDateUtc END,
    ReviewedBy = CASE WHEN @Status IN (N'Reviewed', N'Acknowledged', N'Resolved') THEN COALESCE(NULLIF(@AssignedTo, N''), N'Portal Ops') ELSE ReviewedBy END,
    ModifiedDateUtc = SYSUTCDATETIME()
WHERE ActivityEventId = @Id AND TenantId = @TenantId AND IsDeleted = 0;

UPDATE Portal.AdminRecord
SET Status = @Status,
    JsonData = CASE WHEN ISJSON(JsonData) = 1 THEN JSON_MODIFY(JSON_MODIFY(JsonData, '$.severity', @Status), '$.detail', COALESCE(NULLIF(@RecommendedAction, N''), JSON_VALUE(JsonData, '$.detail'))) ELSE JsonData END,
    ModifiedDateUtc = SYSUTCDATETIME()
WHERE PortalAdminRecordId = @Id AND TenantId = @TenantId AND Kind = N'PortalActivity' AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.Status, AssignedTo = request.AssignedTo ?? string.Empty, RecommendedAction = request.RecommendedAction ?? string.Empty, request.RequiresReview }, cancellationToken: ct));
        return NoContent();
    }

    [HttpGet("capabilities")]
    public async Task<IActionResult> GetCapabilities([FromQuery] Guid tenantId, CancellationToken ct)
    {
        return Ok(await ReadJsonRecordsAsync<PortalCapabilityDto>(tenantId, "PortalCapability", null, ct));
    }

    [HttpGet("branding")]
    public async Task<IActionResult> GetBranding([FromQuery] Guid tenantId, CancellationToken ct)
    {
        return Ok(await ReadSingleJsonRecordAsync<PortalBrandingSettingsDto>(tenantId, "PortalBranding", "branding", ct));
    }

    [HttpGet("mobile")]
    public async Task<IActionResult> GetMobile([FromQuery] Guid tenantId, CancellationToken ct)
    {
        var settings = await ReadSingleJsonRecordAsync<PortalMobileSettingsDto>(tenantId, "PortalMobile", "mobile", ct);
        return settings is null ? NotFound() : Ok(settings);
    }

    [HttpGet("my-account")]
    [Authorize]
    public async Task<IActionResult> GetMyAccount([FromQuery] Guid tenantId, CancellationToken ct)
    {
        if (User.Identity?.IsAuthenticated != true || !AuthenticatedRequestContext.HasTenantAccess(User, tenantId)) return Forbid();
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var account = await GetMyAccountDtoAsync(cn, tenantId, ct);
        return account is null ? NotFound() : Ok(account);
    }

    [HttpPut("my-account/profile")]
    [Authorize(Roles = "TENANT_ADMIN,SYSTEM_ADMIN")]
    public async Task<IActionResult> UpdateMyAccountProfile([FromBody] UpdatePortalMyAccountRequest request, CancellationToken ct)
    {
        if (!CanManagePortalAccount(request.TenantId)) return Forbid();
        var validation = await ValidatePortalTimeZoneAsync(request.TenantId, request.TimeZone, ct);
        if (validation is not null) return validation;
        const string sql = @"
UPDATE Portal.MyAccountProfile
SET AgencyName = @AgencyName,
    AdminName = @AdminName,
    AdminEmail = @AdminEmail,
    AdminRole = @AdminRole,
    AdminPhone = @AdminPhone,
    TimeZone = @TimeZone,
    Locale = @Locale,
    PlanName = @PlanName,
    PlanStatus = @PlanStatus,
    RenewalDateUtc = @RenewalDateUtc,
    PortalUsers = @PortalUsers,
    ActivePortalUsers = @ActivePortalUsers,
    PendingInvites = @PendingInvites,
    OpenRequests = @OpenRequests,
    UrgentRequests = @UrgentRequests,
    SharedDocuments = @SharedDocuments,
    StorageUsedGb = @StorageUsedGb,
    StorageLimitGb = @StorageLimitGb,
    MonthlyLoginCount = @MonthlyLoginCount,
    MobileInstalls = @MobileInstalls,
    ChatSessions30d = @ChatSessions30d,
    ApiCalls30d = @ApiCalls30d,
    MfaEnabled = @MfaEnabled,
    SsoEnabled = @SsoEnabled,
    BrandingPublished = @BrandingPublished,
    MobileAppPublished = @MobileAppPublished,
    ChatEnabled = @ChatEnabled,
    SupportEmail = @SupportEmail,
    SupportPhone = @SupportPhone,
    PortalDomain = @PortalDomain,
    ModifiedDateUtc = SYSUTCDATETIME()
WHERE TenantId = @TenantId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await cn.ExecuteAsync(new CommandDefinition(sql, request, cancellationToken: ct));
        var account = await GetMyAccountDtoAsync(cn, request.TenantId, ct);
        if (account is not null)
            await SyncMyAccountAdminRecordAsync(cn, account, ct);
        return NoContent();
    }

    [HttpGet("white-label")]
    public async Task<IActionResult> GetWhiteLabel([FromQuery] Guid tenantId, CancellationToken ct)
    {
        const string sql = @"
SELECT WhiteLabelConfigurationId AS Id,
       TenantId,
       DisplayName,
       PortalDomain,
       DomainStatus,
       PublishStatus,
       LastPublishedDateUtc,
       PrimaryColor,
       AccentColor,
       NavBackgroundColor,
       NavTextColor,
       LogoUrl,
       FaviconUrl,
       WelcomeMessage,
       SupportEmail,
       SupportPhone,
       ShowAgencyLogo,
       HidePoweredBy,
       ShowNewsWidget,
       ShowSupportChat,
       EnableAnnouncements,
       EnableCrossSellWidget,
       MobileAppName,
       MobileBundleId,
       IosStoreUrl,
       AndroidStoreUrl,
       MobileVersion,
       MinimumMobileVersion,
       MobilePublished,
       BiometricLogin,
       PushNotifications,
       OfflinePolicyView,
       ForceMobileUpdate,
       RequireMfaOnMobile,
       AssistantName,
       AssistantWelcomeMessage,
       ChatWidgetColor,
       ChatPosition,
       ChatEscalationEmail,
       OfficeHours,
       ChatEnabled,
       AiResponsesEnabled,
       LiveHandoffEnabled,
       ShowChatOnMobile,
       AllowFileAttachments,
       TranscriptEmailEnabled,
       IdentityProvider,
       SsoClientId,
       SsoMetadataUrl,
       RedirectUris,
       SsoEnabled,
       MfaRequired,
       AllowSocialLogin,
       AutoProvisionUsers,
       PasswordMinLength,
       SessionTimeoutMinutes,
       MaxFailedLoginAttempts,
       LockoutMinutes,
       RequireUppercase,
       RequireSpecialCharacter,
       IpWhitelistEnabled,
       ActivePortalUsers,
       PendingInvites,
       MobileInstalls,
       ChatSessions30d,
       OpenRequests,
       UrgentRequests,
       SharedDocuments,
       ApiCalls30d,
       CsATScore,
       AiResolutionRate,
       LiveHandoffs30d,
       AverageResponseSeconds,
       ConfigurationJson,
       CreatedDateUtc,
       ModifiedDateUtc
FROM Portal.WhiteLabelConfiguration
WHERE TenantId = @TenantId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var item = await cn.QuerySingleOrDefaultAsync<PortalWhiteLabelConfigurationDto>(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: ct));
        return item is null ? NotFound() : Ok(item);
    }

    [HttpPut("white-label")]
    public async Task<IActionResult> UpdateWhiteLabel([FromBody] UpdatePortalWhiteLabelConfigurationRequest request, CancellationToken ct)
    {
        const string sql = @"
UPDATE Portal.WhiteLabelConfiguration
SET DisplayName = @DisplayName,
    PortalDomain = @PortalDomain,
    DomainStatus = @DomainStatus,
    PublishStatus = @PublishStatus,
    PrimaryColor = @PrimaryColor,
    AccentColor = @AccentColor,
    NavBackgroundColor = @NavBackgroundColor,
    NavTextColor = @NavTextColor,
    LogoUrl = @LogoUrl,
    FaviconUrl = @FaviconUrl,
    WelcomeMessage = @WelcomeMessage,
    SupportEmail = @SupportEmail,
    SupportPhone = @SupportPhone,
    ShowAgencyLogo = @ShowAgencyLogo,
    HidePoweredBy = @HidePoweredBy,
    ShowNewsWidget = @ShowNewsWidget,
    ShowSupportChat = @ShowSupportChat,
    EnableAnnouncements = @EnableAnnouncements,
    EnableCrossSellWidget = @EnableCrossSellWidget,
    MobileAppName = @MobileAppName,
    MobileBundleId = @MobileBundleId,
    IosStoreUrl = @IosStoreUrl,
    AndroidStoreUrl = @AndroidStoreUrl,
    MobileVersion = @MobileVersion,
    MinimumMobileVersion = @MinimumMobileVersion,
    MobilePublished = @MobilePublished,
    BiometricLogin = @BiometricLogin,
    PushNotifications = @PushNotifications,
    OfflinePolicyView = @OfflinePolicyView,
    ForceMobileUpdate = @ForceMobileUpdate,
    RequireMfaOnMobile = @RequireMfaOnMobile,
    AssistantName = @AssistantName,
    AssistantWelcomeMessage = @AssistantWelcomeMessage,
    ChatWidgetColor = @ChatWidgetColor,
    ChatPosition = @ChatPosition,
    ChatEscalationEmail = @ChatEscalationEmail,
    OfficeHours = @OfficeHours,
    ChatEnabled = @ChatEnabled,
    AiResponsesEnabled = @AiResponsesEnabled,
    LiveHandoffEnabled = @LiveHandoffEnabled,
    ShowChatOnMobile = @ShowChatOnMobile,
    AllowFileAttachments = @AllowFileAttachments,
    TranscriptEmailEnabled = @TranscriptEmailEnabled,
    IdentityProvider = @IdentityProvider,
    SsoClientId = @SsoClientId,
    SsoMetadataUrl = @SsoMetadataUrl,
    RedirectUris = @RedirectUris,
    SsoEnabled = @SsoEnabled,
    MfaRequired = @MfaRequired,
    AllowSocialLogin = @AllowSocialLogin,
    AutoProvisionUsers = @AutoProvisionUsers,
    PasswordMinLength = @PasswordMinLength,
    SessionTimeoutMinutes = @SessionTimeoutMinutes,
    MaxFailedLoginAttempts = @MaxFailedLoginAttempts,
    LockoutMinutes = @LockoutMinutes,
    RequireUppercase = @RequireUppercase,
    RequireSpecialCharacter = @RequireSpecialCharacter,
    IpWhitelistEnabled = @IpWhitelistEnabled,
    ConfigurationJson = @ConfigurationJson,
    ModifiedDateUtc = SYSUTCDATETIME()
WHERE TenantId = @TenantId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var affected = await cn.ExecuteAsync(new CommandDefinition(sql, request, cancellationToken: ct));
        if (affected == 0) return NotFound();
        await SyncWhiteLabelAdminRecordsAsync(cn, request, ct);
        return NoContent();
    }

    [HttpPost("white-label/publish")]
    public async Task<IActionResult> PublishWhiteLabel([FromQuery] Guid tenantId, CancellationToken ct)
    {
        const string sql = @"
UPDATE Portal.WhiteLabelConfiguration
SET PublishStatus = N'Live',
    DomainStatus = CASE WHEN DomainStatus = N'Pending DNS' THEN N'Verified' ELSE DomainStatus END,
    LastPublishedDateUtc = SYSUTCDATETIME(),
    ModifiedDateUtc = SYSUTCDATETIME()
WHERE TenantId = @TenantId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var affected = await cn.ExecuteAsync(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: ct));
        return affected == 0 ? NotFound() : NoContent();
    }

    [HttpPost("white-label/action")]
    public async Task<IActionResult> RunWhiteLabelAction([FromQuery] Guid tenantId, [FromQuery] string action, CancellationToken ct)
    {
        (string? DomainStatus, string? PublishStatus, string ConfigPatch) result = action switch
        {
            "verify-domain" => ("Verified", null, "domain verified"),
            "mark-draft" => (null, "Draft", "draft mode"),
            "enable-sso" => (null, null, "sso enabled"),
            "enable-chat" => (null, null, "chat enabled"),
            "force-mobile-update" => (null, null, "mobile update required"),
            _ => (null, null, "action recorded")
        };
        const string sql = @"
UPDATE Portal.WhiteLabelConfiguration
SET DomainStatus = COALESCE(@DomainStatus, DomainStatus),
    PublishStatus = COALESCE(@PublishStatus, PublishStatus),
    SsoEnabled = CASE WHEN @Action = N'enable-sso' THEN 1 ELSE SsoEnabled END,
    ChatEnabled = CASE WHEN @Action = N'enable-chat' THEN 1 ELSE ChatEnabled END,
    ForceMobileUpdate = CASE WHEN @Action = N'force-mobile-update' THEN 1 ELSE ForceMobileUpdate END,
    ConfigurationJson = JSON_MODIFY(CASE WHEN ISJSON(ConfigurationJson) = 1 THEN ConfigurationJson ELSE N'{}' END, '$.lastAction', @ConfigPatch),
    ModifiedDateUtc = SYSUTCDATETIME()
WHERE TenantId = @TenantId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var affected = await cn.ExecuteAsync(new CommandDefinition(sql, new { TenantId = tenantId, Action = action, result.DomainStatus, result.PublishStatus, result.ConfigPatch }, cancellationToken: ct));
        return affected == 0 ? NotFound() : NoContent();
    }

    [HttpGet("metrics/{kind}")]
    public async Task<IActionResult> GetMetrics(string kind, [FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken ct)
    {
        return Ok(await ReadJsonRecordsAsync<PortalMetricRecordDto>(tenantId, kind, searchTerm, ct));
    }

    [HttpGet("chat-sessions")]
    public async Task<IActionResult> GetChatSessions([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken ct)
    {
        const string sql = @"
SELECT ChatSessionId AS Id,
       TenantId,
       SessionNumber,
       ClientName,
       AccountName,
       ContactEmail,
       Channel,
       Topic,
       Status,
       Priority,
       Sentiment,
       AssignedTo,
       Summary,
       NextBestAction,
       StartedDateUtc,
       LastMessageDateUtc,
       ResolvedDateUtc,
       MessageCount,
       WaitSeconds,
       SlaDueDateUtc,
       AiHandled,
       HandoffRequired,
       ReviewedDateUtc
FROM Portal.ChatSession
WHERE TenantId = @TenantId AND IsDeleted = 0
  AND (@SearchTerm IS NULL OR @SearchTerm = ''
       OR SessionNumber LIKE '%' + @SearchTerm + '%'
       OR ClientName LIKE '%' + @SearchTerm + '%'
       OR AccountName LIKE '%' + @SearchTerm + '%'
       OR ContactEmail LIKE '%' + @SearchTerm + '%'
       OR Topic LIKE '%' + @SearchTerm + '%'
       OR Status LIKE '%' + @SearchTerm + '%'
       OR Priority LIKE '%' + @SearchTerm + '%'
       OR Sentiment LIKE '%' + @SearchTerm + '%'
       OR AssignedTo LIKE '%' + @SearchTerm + '%'
       OR Summary LIKE '%' + @SearchTerm + '%')
ORDER BY CASE WHEN HandoffRequired = 1 THEN 0 WHEN Status = N'Open' THEN 1 WHEN ReviewedDateUtc IS NULL THEN 2 ELSE 3 END,
         CASE Priority WHEN N'Urgent' THEN 0 WHEN N'High' THEN 1 WHEN N'Normal' THEN 2 ELSE 3 END,
         LastMessageDateUtc DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var items = (await cn.QueryAsync<PortalChatSessionDto>(new CommandDefinition(sql, new { TenantId = tenantId, SearchTerm = searchTerm }, cancellationToken: ct))).AsList();
        return Ok(new PagedResult<PortalChatSessionDto> { Items = items, TotalCount = items.Count, PageNumber = 1, PageSize = items.Count });
    }

    [HttpPost("chat-sessions/{id:guid}/status")]
    public async Task<IActionResult> UpdateChatSessionStatus(Guid id, [FromBody] UpdatePortalChatSessionStatusRequest request, CancellationToken ct)
    {
        const string sql = @"
UPDATE Portal.ChatSession
SET Status = @Status,
    AssignedTo = COALESCE(NULLIF(@AssignedTo, N''), AssignedTo),
    NextBestAction = COALESCE(NULLIF(@NextBestAction, N''), NextBestAction),
    ReviewedDateUtc = CASE WHEN @Status IN (N'Reviewed', N'Resolved by Agent', N'AI Resolved') THEN COALESCE(ReviewedDateUtc, SYSUTCDATETIME()) ELSE ReviewedDateUtc END,
    ResolvedDateUtc = CASE WHEN @Status IN (N'Resolved by Agent', N'AI Resolved') THEN COALESCE(ResolvedDateUtc, SYSUTCDATETIME()) ELSE ResolvedDateUtc END,
    HandoffRequired = CASE WHEN @Status IN (N'Reviewed', N'Resolved by Agent', N'AI Resolved') THEN 0 ELSE HandoffRequired END,
    ModifiedDateUtc = SYSUTCDATETIME()
WHERE ChatSessionId = @Id AND TenantId = @TenantId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var affected = await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.Status, request.AssignedTo, request.NextBestAction }, cancellationToken: ct));
        return affected == 0 ? NotFound() : NoContent();
    }

    [HttpPut("my-account")]
    [Authorize(Roles = "TENANT_ADMIN,SYSTEM_ADMIN")]
    public async Task<IActionResult> UpdateMyAccount([FromQuery] Guid tenantId, [FromBody] PortalMyAccountDto account, CancellationToken ct)
    {
        if (!CanManagePortalAccount(tenantId) || (account.TenantId != Guid.Empty && account.TenantId != tenantId)) return Forbid();
        var validation = await ValidatePortalTimeZoneAsync(tenantId, account.TimeZone, ct);
        if (validation is not null) return validation;
        account.TenantId = tenantId;
        const string sql = @"
UPDATE Portal.MyAccountProfile
SET AgencyName = @AgencyName,
    AdminName = @AdminName,
    AdminEmail = @AdminEmail,
    AdminRole = @AdminRole,
    AdminPhone = @AdminPhone,
    TimeZone = @TimeZone,
    Locale = @Locale,
    PlanName = @PlanName,
    PlanStatus = @PlanStatus,
    RenewalDateUtc = @RenewalDateUtc,
    PortalUsers = @PortalUsers,
    ActivePortalUsers = @ActivePortalUsers,
    PendingInvites = @PendingInvites,
    OpenRequests = @OpenRequests,
    UrgentRequests = @UrgentRequests,
    SharedDocuments = @SharedDocuments,
    StorageUsedGb = @StorageUsedGb,
    StorageLimitGb = @StorageLimitGb,
    MonthlyLoginCount = @MonthlyLoginCount,
    MobileInstalls = @MobileInstalls,
    ChatSessions30d = @ChatSessions30d,
    ApiCalls30d = @ApiCalls30d,
    MfaEnabled = @MfaEnabled,
    SsoEnabled = @SsoEnabled,
    BrandingPublished = @BrandingPublished,
    MobileAppPublished = @MobileAppPublished,
    ChatEnabled = @ChatEnabled,
    SupportEmail = @SupportEmail,
    SupportPhone = @SupportPhone,
    PortalDomain = @PortalDomain,
    HealthJson = @HealthJson,
    ActivityJson = @ActivityJson,
    ModifiedDateUtc = SYSUTCDATETIME()
WHERE TenantId = @TenantId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            account.TenantId,
            account.AgencyName,
            account.AdminName,
            account.AdminEmail,
            account.AdminRole,
            account.AdminPhone,
            account.TimeZone,
            account.Locale,
            account.PlanName,
            account.PlanStatus,
            account.RenewalDateUtc,
            account.PortalUsers,
            account.ActivePortalUsers,
            account.PendingInvites,
            account.OpenRequests,
            account.UrgentRequests,
            account.SharedDocuments,
            account.StorageUsedGb,
            account.StorageLimitGb,
            account.MonthlyLoginCount,
            account.MobileInstalls,
            account.ChatSessions30d,
            account.ApiCalls30d,
            account.MfaEnabled,
            account.SsoEnabled,
            account.BrandingPublished,
            account.MobileAppPublished,
            account.ChatEnabled,
            account.SupportEmail,
            account.SupportPhone,
            account.PortalDomain,
            HealthJson = JsonSerializer.Serialize(account.HealthChecks, JsonOptions),
            ActivityJson = JsonSerializer.Serialize(account.RecentActivity, JsonOptions)
        }, cancellationToken: ct));
        var saved = await GetMyAccountDtoAsync(cn, tenantId, ct);
        if (saved is not null)
            await SyncMyAccountAdminRecordAsync(cn, saved, ct);
        return NoContent();
    }

    [HttpPost("records")]
    public async Task<IActionResult> CreateRecord([FromBody] UpsertPortalAdminRecordRequest request, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        const string sql = @"
INSERT INTO Portal.AdminRecord (PortalAdminRecordId, TenantId, Kind, Code, Name, Status, JsonData, CreatedDateUtc, IsDeleted)
VALUES (@Id, @TenantId, @Kind, @Code, @Name, @Status, @JsonData, SYSUTCDATETIME(), 0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.Kind, request.Code, request.Name, request.Status, request.JsonData }, cancellationToken: ct));
        return Ok(new IdResult { Id = id });
    }

    [HttpPut("records/{id:guid}")]
    public async Task<IActionResult> UpdateRecord(Guid id, [FromBody] UpsertPortalAdminRecordRequest request, CancellationToken ct)
    {
        const string sql = @"
UPDATE Portal.AdminRecord
SET Code = @Code, Name = @Name, Status = @Status, JsonData = @JsonData, ModifiedDateUtc = SYSUTCDATETIME()
WHERE PortalAdminRecordId = @Id AND TenantId = @TenantId AND Kind = @Kind AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.Kind, request.Code, request.Name, request.Status, request.JsonData }, cancellationToken: ct));
        return NoContent();
    }

    private static async Task SyncWhiteLabelAdminRecordsAsync(System.Data.IDbConnection cn, UpdatePortalWhiteLabelConfigurationRequest request, CancellationToken ct)
    {
        var branding = new PortalBrandingSettingsDto
        {
            DisplayName = request.DisplayName,
            Domain = request.PortalDomain,
            SupportEmail = request.SupportEmail,
            SupportPhone = request.SupportPhone,
            WelcomeMessage = request.WelcomeMessage,
            PrimaryColor = request.PrimaryColor,
            AccentColor = request.AccentColor,
            NavBg = request.NavBackgroundColor,
            NavText = request.NavTextColor,
            EmailFromName = request.DisplayName,
            EmailReplyTo = request.SupportEmail,
            EmailFooter = $"{request.DisplayName} · Client Portal Support · {request.SupportPhone}",
            ShowAgencyLogo = request.ShowAgencyLogo,
            ShowPoweredBy = !request.HidePoweredBy,
            ShowSupportChat = request.ShowSupportChat,
            ShowNewsWidget = request.ShowNewsWidget
        };
        var mobile = new PortalMobileSettingsDto
        {
            AppName = request.MobileAppName,
            IosUrl = request.IosStoreUrl,
            AndroidUrl = request.AndroidStoreUrl,
            BundleId = request.MobileBundleId,
            AppVersion = request.MobileVersion,
            BiometricLogin = request.BiometricLogin,
            ForceAppLock = request.ForceMobileUpdate,
            LockTimeoutMinutes = request.SessionTimeoutMinutes,
            RequireMfaOnMobile = request.RequireMfaOnMobile
        };

        var brandingJson = JsonSerializer.Serialize(branding, JsonOptions);
        var mobileJson = JsonSerializer.Serialize(mobile, JsonOptions);
        const string sql = @"
UPDATE Portal.AdminRecord
SET Name = @BrandingName, Status = @BrandingStatus, JsonData = @BrandingJson, ModifiedDateUtc = SYSUTCDATETIME()
WHERE TenantId = @TenantId AND Kind = N'PortalBranding' AND Code = N'branding' AND IsDeleted = 0;

IF @@ROWCOUNT = 0
BEGIN
    INSERT INTO Portal.AdminRecord (PortalAdminRecordId, TenantId, Kind, Code, Name, Status, JsonData, CreatedDateUtc, IsDeleted)
    VALUES (NEWID(), @TenantId, N'PortalBranding', N'branding', @BrandingName, @BrandingStatus, @BrandingJson, SYSUTCDATETIME(), 0);
END;

UPDATE Portal.AdminRecord
SET Name = @MobileName, Status = @MobileStatus, JsonData = @MobileJson, ModifiedDateUtc = SYSUTCDATETIME()
WHERE TenantId = @TenantId AND Kind = N'PortalMobile' AND Code = N'mobile' AND IsDeleted = 0;

IF @@ROWCOUNT = 0
BEGIN
    INSERT INTO Portal.AdminRecord (PortalAdminRecordId, TenantId, Kind, Code, Name, Status, JsonData, CreatedDateUtc, IsDeleted)
    VALUES (NEWID(), @TenantId, N'PortalMobile', N'mobile', @MobileName, @MobileStatus, @MobileJson, SYSUTCDATETIME(), 0);
END;";
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            request.TenantId,
            BrandingName = request.DisplayName,
            BrandingStatus = request.PublishStatus,
            BrandingJson = brandingJson,
            MobileName = request.MobileAppName,
            MobileStatus = request.MobilePublished ? "Published" : "Draft",
            MobileJson = mobileJson
        }, cancellationToken: ct));
    }

    private bool CanManagePortalAccount(Guid tenantId)
        => User.Identity?.IsAuthenticated == true
            && AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
            && (User.IsInRole("TENANT_ADMIN") || User.IsInRole("SYSTEM_ADMIN"));

    private async Task<IActionResult?> ValidatePortalTimeZoneAsync(Guid tenantId, string timeZone, CancellationToken ct)
    {
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var current = await cn.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            "SELECT TimeZone FROM Portal.MyAccountProfile WHERE TenantId=@tenantId AND IsDeleted=0;", new { tenantId }, cancellationToken: ct));
        if (current is null) return NotFound();
        if (string.IsNullOrWhiteSpace(timeZone) || timeZone.Length > 120)
            return BadRequest("A portal default timezone of at most 120 characters is required.");
        if (string.Equals(current, timeZone, StringComparison.Ordinal)) return null;
        var active = await cn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM Master.TimeZone WHERE TimeZoneName=@timeZone AND IsActive=1;", new { timeZone }, cancellationToken: ct));
        if (active == 0) return BadRequest("Select an active portal default timezone from the catalog.");
        try { _ = TimeZoneInfo.FindSystemTimeZoneById(timeZone); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        { return BadRequest($"Portal default timezone is unavailable: {ex.Message}"); }
        return null;
    }

    private static async Task<PortalMyAccountDto?> GetMyAccountDtoAsync(System.Data.IDbConnection cn, Guid tenantId, CancellationToken ct)
    {
        const string sql = @"
SELECT TOP 1 MyAccountProfileId AS Id,
       TenantId,
       AgencyName,
       AdminName,
       AdminEmail,
       AdminRole,
       AdminPhone,
       TimeZone,
       Locale,
       PlanName,
       PlanStatus,
       RenewalDateUtc,
       PortalUsers,
       ActivePortalUsers,
       PendingInvites,
       OpenRequests,
       UrgentRequests,
       SharedDocuments,
       StorageUsedGb,
       StorageLimitGb,
       MonthlyLoginCount,
       MobileInstalls,
       ChatSessions30d,
       ApiCalls30d,
       LastPortalPublishUtc,
       LastAdminLoginUtc,
       MfaEnabled,
       SsoEnabled,
       BrandingPublished,
       MobileAppPublished,
       ChatEnabled,
       SupportEmail,
       SupportPhone,
       PortalDomain,
       HealthJson,
       ActivityJson
FROM Portal.MyAccountProfile
WHERE TenantId = @TenantId AND IsDeleted = 0;";
        var row = await cn.QuerySingleOrDefaultAsync<MyAccountProfileRow>(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: ct));
        return row?.ToDto();
    }

    private static async Task SyncMyAccountAdminRecordAsync(System.Data.IDbConnection cn, PortalMyAccountDto account, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(account, JsonOptions);
        const string sql = @"
UPDATE Portal.AdminRecord
SET Name = @Name, Status = @Status, JsonData = @JsonData, ModifiedDateUtc = SYSUTCDATETIME()
WHERE TenantId = @TenantId AND Kind = N'PortalMyAccount' AND Code = N'my-account' AND IsDeleted = 0;

IF @@ROWCOUNT = 0
BEGIN
    INSERT INTO Portal.AdminRecord (PortalAdminRecordId, TenantId, Kind, Code, Name, Status, JsonData, CreatedDateUtc, IsDeleted)
    VALUES (NEWID(), @TenantId, N'PortalMyAccount', N'my-account', @Name, @Status, @JsonData, SYSUTCDATETIME(), 0);
END;";
        await cn.ExecuteAsync(new CommandDefinition(sql, new { account.TenantId, Name = account.AgencyName, Status = account.PlanStatus, JsonData = json }, cancellationToken: ct));
    }

    private static async Task SyncMobileInstallAdminRecordsAsync(System.Data.IDbConnection cn, Guid tenantId, CancellationToken ct)
    {
        const string readSql = @"
SELECT MobileInstallId AS Id,
       TenantId,
       InstallNumber,
       AccountName,
       UserName,
       UserEmail,
       Platform,
       DeviceModel,
       AppVersion,
       OsVersion,
       Status,
       ComplianceStatus,
       RiskLevel,
       EnrollmentType,
       LastIpAddress,
       LastLocation,
       PushTokenStatus,
       RecommendedAction,
       InstalledDateUtc,
       LastSeenDateUtc,
       LastPushDateUtc,
       Sessions30d,
       DocumentsViewed30d,
       RequestsSubmitted30d,
       PushesSent30d,
       BiometricEnabled,
       MfaVerified,
       OfflineAccessEnabled,
       UpdateRequired,
       TrustedDevice,
       CreatedDateUtc,
       ModifiedDateUtc
FROM Portal.MobileInstall
WHERE TenantId = @TenantId AND IsDeleted = 0;";
        var installs = (await cn.QueryAsync<PortalMobileInstallDto>(new CommandDefinition(readSql, new { TenantId = tenantId }, cancellationToken: ct))).AsList();
        const string upsertSql = @"
UPDATE Portal.AdminRecord
SET Name = @Name, Status = @Status, JsonData = @JsonData, ModifiedDateUtc = SYSUTCDATETIME()
WHERE TenantId = @TenantId AND Kind = N'PortalMobileInstall' AND Code = @Code AND IsDeleted = 0;

IF @@ROWCOUNT = 0
BEGIN
    INSERT INTO Portal.AdminRecord (PortalAdminRecordId, TenantId, Kind, Code, Name, Status, JsonData, CreatedDateUtc, IsDeleted)
    VALUES (@Id, @TenantId, N'PortalMobileInstall', @Code, @Name, @Status, @JsonData, SYSUTCDATETIME(), 0);
END;";
        foreach (var install in installs)
        {
            var metric = new PortalMetricRecordDto
            {
                Id = install.Id,
                Name = install.AccountName,
                Category = install.Platform,
                Status = install.Status,
                Owner = install.UserName,
                Detail = $"{install.DeviceModel} · v{install.AppVersion} · {install.ComplianceStatus}",
                EventDateUtc = install.LastSeenDateUtc,
                Count = 1,
                Amount = install.Sessions30d
            };
            await cn.ExecuteAsync(new CommandDefinition(upsertSql, new { install.Id, install.TenantId, Code = install.InstallNumber, Name = install.UserName, install.Status, JsonData = JsonSerializer.Serialize(metric, JsonOptions) }, cancellationToken: ct));
        }
    }

    private static async Task SyncApiUsageAdminRecordsAsync(System.Data.IDbConnection cn, Guid tenantId, CancellationToken ct)
    {
        const string readSql = @"
SELECT ApiUsageId AS Id,
       TenantId,
       EndpointCode,
       EndpointName,
       Method,
       Route,
       IntegrationName,
       ApiKeyName,
       Status,
       HealthStatus,
       Priority,
       Owner,
       Detail,
       RecommendedAction,
       LastCallUtc,
       Calls30d,
       SuccessCount30d,
       WarningCount30d,
       ErrorCount30d,
       AvgLatencyMs,
       P95LatencyMs,
       RateLimitPerMinute,
       QuotaUsedPercent,
       WebhookDeliveries30d,
       RetryCount30d,
       RequiresReview,
       ReviewedDateUtc,
       CreatedDateUtc,
       ModifiedDateUtc
FROM Portal.ApiUsage
WHERE TenantId = @TenantId AND IsDeleted = 0;";
        var records = (await cn.QueryAsync<PortalApiUsageDto>(new CommandDefinition(readSql, new { TenantId = tenantId }, cancellationToken: ct))).AsList();
        const string upsertSql = @"
UPDATE Portal.AdminRecord
SET Name = @Name, Status = @Status, JsonData = @JsonData, ModifiedDateUtc = SYSUTCDATETIME()
WHERE TenantId = @TenantId AND Kind = N'PortalApiUsage' AND Code = @Code AND IsDeleted = 0;

IF @@ROWCOUNT = 0
BEGIN
    INSERT INTO Portal.AdminRecord (PortalAdminRecordId, TenantId, Kind, Code, Name, Status, JsonData, CreatedDateUtc, IsDeleted)
    VALUES (@Id, @TenantId, N'PortalApiUsage', @Code, @Name, @Status, @JsonData, SYSUTCDATETIME(), 0);
END;";
        foreach (var item in records)
        {
            var metric = new PortalMetricRecordDto
            {
                Id = item.Id,
                Name = $"{item.Method} {item.Route}",
                Category = item.IntegrationName,
                Status = item.Status,
                Owner = item.ApiKeyName,
                Detail = $"{item.HealthStatus} · {item.Detail}",
                EventDateUtc = item.LastCallUtc,
                Count = item.Calls30d,
                Amount = item.QuotaUsedPercent
            };
            await cn.ExecuteAsync(new CommandDefinition(upsertSql, new { item.Id, item.TenantId, Code = item.EndpointCode, Name = item.EndpointName, item.Status, JsonData = JsonSerializer.Serialize(metric, JsonOptions) }, cancellationToken: ct));
        }
    }

    private sealed class MyAccountProfileRow
    {
        public Guid Id { get; set; }
        public Guid TenantId { get; set; }
        public string AgencyName { get; set; } = string.Empty;
        public string AdminName { get; set; } = string.Empty;
        public string AdminEmail { get; set; } = string.Empty;
        public string AdminRole { get; set; } = string.Empty;
        public string AdminPhone { get; set; } = string.Empty;
        public string TimeZone { get; set; } = string.Empty;
        public string Locale { get; set; } = string.Empty;
        public string PlanName { get; set; } = string.Empty;
        public string PlanStatus { get; set; } = string.Empty;
        public DateTime RenewalDateUtc { get; set; }
        public int PortalUsers { get; set; }
        public int ActivePortalUsers { get; set; }
        public int PendingInvites { get; set; }
        public int OpenRequests { get; set; }
        public int UrgentRequests { get; set; }
        public int SharedDocuments { get; set; }
        public int StorageUsedGb { get; set; }
        public int StorageLimitGb { get; set; }
        public int MonthlyLoginCount { get; set; }
        public int MobileInstalls { get; set; }
        public int ChatSessions30d { get; set; }
        public int ApiCalls30d { get; set; }
        public DateTime LastPortalPublishUtc { get; set; }
        public DateTime LastAdminLoginUtc { get; set; }
        public bool MfaEnabled { get; set; }
        public bool SsoEnabled { get; set; }
        public bool BrandingPublished { get; set; }
        public bool MobileAppPublished { get; set; }
        public bool ChatEnabled { get; set; }
        public string SupportEmail { get; set; } = string.Empty;
        public string SupportPhone { get; set; } = string.Empty;
        public string PortalDomain { get; set; } = string.Empty;
        public string HealthJson { get; set; } = "[]";
        public string ActivityJson { get; set; } = "[]";

        public PortalMyAccountDto ToDto() => new()
        {
            TenantId = TenantId,
            AgencyName = AgencyName,
            AdminName = AdminName,
            AdminEmail = AdminEmail,
            AdminRole = AdminRole,
            AdminPhone = AdminPhone,
            TimeZone = TimeZone,
            Locale = Locale,
            PlanName = PlanName,
            PlanStatus = PlanStatus,
            RenewalDateUtc = RenewalDateUtc,
            PortalUsers = PortalUsers,
            ActivePortalUsers = ActivePortalUsers,
            PendingInvites = PendingInvites,
            OpenRequests = OpenRequests,
            UrgentRequests = UrgentRequests,
            SharedDocuments = SharedDocuments,
            StorageUsedGb = StorageUsedGb,
            StorageLimitGb = StorageLimitGb,
            MonthlyLoginCount = MonthlyLoginCount,
            MobileInstalls = MobileInstalls,
            ChatSessions30d = ChatSessions30d,
            ApiCalls30d = ApiCalls30d,
            LastPortalPublishUtc = LastPortalPublishUtc,
            LastAdminLoginUtc = LastAdminLoginUtc,
            MfaEnabled = MfaEnabled,
            SsoEnabled = SsoEnabled,
            BrandingPublished = BrandingPublished,
            MobileAppPublished = MobileAppPublished,
            ChatEnabled = ChatEnabled,
            SupportEmail = SupportEmail,
            SupportPhone = SupportPhone,
            PortalDomain = PortalDomain,
            HealthChecks = DeserializeList<PortalAccountHealthDto>(HealthJson),
            RecentActivity = DeserializeList<PortalAccountActivityDto>(ActivityJson)
        };
    }

    private static List<T> DeserializeList<T>(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<T>>(json, JsonOptions) ?? []; }
        catch { return []; }
    }

    [HttpPost("records/{id:guid}/status")]
    public async Task<IActionResult> SetStatus(Guid id, [FromQuery] string status, CancellationToken ct)
    {
        const string sql = @"
UPDATE Portal.AdminRecord
SET Status = @Status,
    JsonData = CASE WHEN ISJSON(JsonData) = 1 THEN JSON_MODIFY(JsonData, '$.status', @Status) ELSE JsonData END,
    ModifiedDateUtc = SYSUTCDATETIME()
WHERE PortalAdminRecordId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, Status = status }, cancellationToken: ct));
        return NoContent();
    }

    [HttpDelete("records/{id:guid}")]
    public async Task<IActionResult> DeleteRecord(Guid id, CancellationToken ct)
    {
        const string sql = "UPDATE Portal.AdminRecord SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME() WHERE PortalAdminRecordId = @Id;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: ct));
        return NoContent();
    }

    private async Task<PagedResult<T>> ReadJsonRecordsAsync<T>(Guid tenantId, string kind, string? searchTerm, CancellationToken ct)
    {
        const string sql = @"
SELECT PortalAdminRecordId, JsonData
FROM Portal.AdminRecord
WHERE TenantId = @TenantId AND Kind = @Kind AND IsDeleted = 0
  AND (@SearchTerm IS NULL OR @SearchTerm = '' OR Name LIKE '%' + @SearchTerm + '%' OR JsonData LIKE '%' + @SearchTerm + '%')
ORDER BY CreatedDateUtc DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var rows = await cn.QueryAsync<(Guid PortalAdminRecordId, string JsonData)>(new CommandDefinition(sql, new { TenantId = tenantId, Kind = kind, SearchTerm = searchTerm }, cancellationToken: ct));
        var items = rows.Select(row =>
        {
            var item = JsonSerializer.Deserialize<T>(row.JsonData, JsonOptions)!;
            var idProperty = typeof(T).GetProperty("Id");
            if (idProperty?.PropertyType == typeof(Guid)) idProperty.SetValue(item, row.PortalAdminRecordId);
            return item;
        }).ToList();
        return new PagedResult<T> { Items = items, TotalCount = items.Count, PageNumber = 1, PageSize = items.Count };
    }

    private async Task<T?> ReadSingleJsonRecordAsync<T>(Guid tenantId, string kind, string code, CancellationToken ct)
    {
        const string sql = @"
SELECT TOP 1 JsonData
FROM Portal.AdminRecord
WHERE TenantId = @TenantId AND Kind = @Kind AND Code = @Code AND IsDeleted = 0
ORDER BY CreatedDateUtc DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var json = await cn.QuerySingleOrDefaultAsync<string>(new CommandDefinition(sql, new { TenantId = tenantId, Kind = kind, Code = code }, cancellationToken: ct));
        return string.IsNullOrWhiteSpace(json) ? default : JsonSerializer.Deserialize<T>(json, JsonOptions);
    }
}
