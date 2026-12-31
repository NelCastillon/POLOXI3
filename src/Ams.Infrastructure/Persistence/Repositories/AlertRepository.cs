using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Alerts;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class AlertRepository : IAlertRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;

    public AlertRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    public async Task<PagedResult<AlertDto>> SearchAsync(string? searchTerm, string? statusCode, string? severityCode, string? regionCode = null, Guid? tenantId = null, bool? openOnly = null, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        const string sql = @"
;WITH Cte AS
(
    SELECT AlertId, AlertName, AlertTypeCode, ServiceName, SeverityCode, StatusCode, RegionCode, TenantId, OwnerUserId,
           Message, TriggeredDateUtc, AcknowledgedByUserId, AcknowledgedDateUtc,
           ResolvedByUserId, ResolvedDateUtc, EscalatedDateUtc, Notes, CreatedDateUtc
    FROM Core.Alert
    WHERE IsDeleted = 0
      AND (@StatusCode   IS NULL OR @StatusCode   = '' OR StatusCode   = @StatusCode)
      AND (@SeverityCode IS NULL OR @SeverityCode = '' OR SeverityCode = @SeverityCode)
      AND (@RegionCode   IS NULL OR @RegionCode   = '' OR RegionCode   = @RegionCode)
      AND (@TenantId     IS NULL OR TenantId = @TenantId)
      AND (@OpenOnly     IS NULL OR @OpenOnly = 0 OR (StatusCode NOT IN ('Resolved','Closed') AND ResolvedDateUtc IS NULL))
      AND (@SearchTerm   IS NULL OR @SearchTerm   = ''
           OR AlertName   LIKE '%' + @SearchTerm + '%'
           OR ServiceName LIKE '%' + @SearchTerm + '%'
            OR Message     LIKE '%' + @SearchTerm + '%'
            OR AlertTypeCode LIKE '%' + @SearchTerm + '%'
            OR StatusCode LIKE '%' + @SearchTerm + '%'
            OR SeverityCode LIKE '%' + @SearchTerm + '%'
            OR RegionCode LIKE '%' + @SearchTerm + '%'
            OR Notes LIKE '%' + @SearchTerm + '%')
)
SELECT COUNT(*) FROM Cte;

;WITH Cte AS
(
    SELECT AlertId, AlertName, AlertTypeCode, ServiceName, SeverityCode, StatusCode, RegionCode, TenantId, OwnerUserId,
           Message, TriggeredDateUtc, AcknowledgedByUserId, AcknowledgedDateUtc,
           ResolvedByUserId, ResolvedDateUtc, EscalatedDateUtc, Notes, CreatedDateUtc
    FROM Core.Alert
    WHERE IsDeleted = 0
      AND (@StatusCode   IS NULL OR @StatusCode   = '' OR StatusCode   = @StatusCode)
      AND (@SeverityCode IS NULL OR @SeverityCode = '' OR SeverityCode = @SeverityCode)
      AND (@RegionCode   IS NULL OR @RegionCode   = '' OR RegionCode   = @RegionCode)
      AND (@TenantId     IS NULL OR TenantId = @TenantId)
      AND (@OpenOnly     IS NULL OR @OpenOnly = 0 OR (StatusCode NOT IN ('Resolved','Closed') AND ResolvedDateUtc IS NULL))
      AND (@SearchTerm   IS NULL OR @SearchTerm   = ''
           OR AlertName   LIKE '%' + @SearchTerm + '%'
           OR ServiceName LIKE '%' + @SearchTerm + '%'
            OR Message     LIKE '%' + @SearchTerm + '%'
            OR AlertTypeCode LIKE '%' + @SearchTerm + '%'
            OR StatusCode LIKE '%' + @SearchTerm + '%'
            OR SeverityCode LIKE '%' + @SearchTerm + '%'
            OR RegionCode LIKE '%' + @SearchTerm + '%'
            OR Notes LIKE '%' + @SearchTerm + '%')
)
SELECT * FROM Cte
ORDER BY
    CASE LOWER(SeverityCode) WHEN 'critical' THEN 0 WHEN 'high' THEN 1 WHEN 'medium' THEN 2 WHEN 'low' THEN 3 ELSE 4 END,
    CASE LOWER(StatusCode) WHEN 'open' THEN 0 WHEN 'acknowledged' THEN 1 WHEN 'resolved' THEN 3 WHEN 'closed' THEN 4 ELSE 2 END,
    TriggeredDateUtc DESC, AlertId
OFFSET (@PageNumber - 1) * @PageSize ROWS FETCH NEXT @PageSize ROWS ONLY;";

        using var conn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await conn.QueryMultipleAsync(sql, new
        {
            SearchTerm   = searchTerm,
            StatusCode   = statusCode,
            SeverityCode = severityCode,
            RegionCode   = regionCode,
            TenantId     = tenantId,
            OpenOnly     = openOnly,
            PageNumber   = pageNumber,
            PageSize     = pageSize
        });

        var total = await multi.ReadSingleAsync<int>();
        var items = (await multi.ReadAsync<AlertDto>()).ToList();
        return new PagedResult<AlertDto>
        {
            Items      = items,
            TotalCount = total,
            PageNumber = pageNumber,
            PageSize   = pageSize
        };
    }

    public async Task<AlertDto?> GetByIdAsync(Guid alertId, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SELECT AlertId, AlertName, AlertTypeCode, ServiceName, SeverityCode, StatusCode, RegionCode, TenantId, OwnerUserId,
       Message, TriggeredDateUtc, AcknowledgedByUserId, AcknowledgedDateUtc,
       ResolvedByUserId, ResolvedDateUtc, EscalatedDateUtc, Notes, CreatedDateUtc
FROM Core.Alert
WHERE AlertId = @AlertId AND IsDeleted = 0;";

        using var conn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await conn.QuerySingleOrDefaultAsync<AlertDto>(sql, new { AlertId = alertId });
    }

    public async Task<bool> AcknowledgeAsync(Guid alertId, AcknowledgeAlertRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
UPDATE Core.Alert
SET StatusCode           = 'Acknowledged',
    AcknowledgedByUserId = @AcknowledgedByUserId,
    AcknowledgedDateUtc  = SYSUTCDATETIME(),
    Notes                = COALESCE(@Notes, Notes)
WHERE AlertId = @AlertId AND IsDeleted = 0 AND ((@PlatformAlert = 1 AND TenantId IS NULL) OR (@PlatformAlert = 0 AND TenantId = @TenantScope))
  AND StatusCode = 'Open' AND ResolvedDateUtc IS NULL;";

        using var conn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await conn.ExecuteAsync(new CommandDefinition(sql, new { AlertId = alertId, request.TenantScope, request.PlatformAlert, request.AcknowledgedByUserId, request.Notes }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<bool> ResolveAsync(Guid alertId, ResolveAlertRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
UPDATE Core.Alert
SET StatusCode        = 'Resolved',
    ResolvedByUserId  = @ResolvedByUserId,
    ResolvedDateUtc   = SYSUTCDATETIME(),
    Notes             = COALESCE(@Notes, Notes)
WHERE AlertId = @AlertId AND IsDeleted = 0 AND ((@PlatformAlert = 1 AND TenantId IS NULL) OR (@PlatformAlert = 0 AND TenantId = @TenantScope))
  AND StatusCode NOT IN ('Resolved', 'Closed') AND ResolvedDateUtc IS NULL;";

        using var conn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await conn.ExecuteAsync(new CommandDefinition(sql, new { AlertId = alertId, request.TenantScope, request.PlatformAlert, request.ResolvedByUserId, request.Notes }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<bool> AssignAsync(Guid alertId, AssignAlertRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
UPDATE Core.Alert
SET OwnerUserId = @OwnerUserId,
    Notes       = COALESCE(@Notes, Notes)
WHERE AlertId = @AlertId AND IsDeleted = 0 AND ((@PlatformAlert = 1 AND TenantId IS NULL) OR (@PlatformAlert = 0 AND TenantId = @TenantScope))
  AND StatusCode NOT IN ('Resolved', 'Closed') AND ResolvedDateUtc IS NULL
  AND (@OwnerUserId IS NULL OR EXISTS (SELECT 1 FROM IAM.[User] u WHERE u.UserId = @OwnerUserId
      AND u.TenantId = @TenantScope AND u.IsActive = 1 AND u.IsDeleted = 0));";

        using var conn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await conn.ExecuteAsync(new CommandDefinition(sql, new { AlertId = alertId, request.TenantScope, request.PlatformAlert, request.OwnerUserId, request.Notes }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<bool> EscalateAsync(Guid alertId, EscalateAlertRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
UPDATE Core.Alert
SET SeverityCode     = COALESCE(@SeverityCode, SeverityCode),
    EscalatedDateUtc = SYSUTCDATETIME(),
    Notes            = COALESCE(@Notes, Notes)
WHERE AlertId = @AlertId AND IsDeleted = 0 AND ((@PlatformAlert = 1 AND TenantId IS NULL) OR (@PlatformAlert = 0 AND TenantId = @TenantScope))
  AND StatusCode NOT IN ('Resolved', 'Closed') AND ResolvedDateUtc IS NULL AND EscalatedDateUtc IS NULL;";

        using var conn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await conn.ExecuteAsync(new CommandDefinition(sql, new { AlertId = alertId, request.TenantScope, request.PlatformAlert, request.SeverityCode, request.Notes }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<int> GetOpenCountAsync(CancellationToken cancellationToken = default)
    {
        const string sql = "SELECT COUNT(*) FROM Core.Alert WHERE StatusCode NOT IN ('Resolved','Closed') AND IsDeleted = 0;";
        using var conn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await conn.ExecuteScalarAsync<int>(sql);
    }
}
