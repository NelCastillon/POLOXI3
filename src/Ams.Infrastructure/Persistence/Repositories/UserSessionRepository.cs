using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class UserSessionRepository : IUserSessionRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;

    public UserSessionRepository(ISqlConnectionFactory connectionFactory)
        => _connectionFactory = connectionFactory;

    public async Task CreateApiSessionAsync(Guid sessionId, Guid tenantId, Guid userId, DateTime expiresUtc, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO IAM.UserSession (SessionId, TenantId, UserId, SessionToken, IpAddress, UserAgent, LoginDateUtc, LastActivityDateUtc, ExpiresDateUtc, IsRevoked, CreatedDateUtc, IsDeleted)
            VALUES (@SessionId, @TenantId, @UserId, CONCAT(N'API:', CONVERT(nvarchar(36), @SessionId)), LEFT(@IpAddress, 64), LEFT(@UserAgent, 512), SYSUTCDATETIME(), SYSUTCDATETIME(), @ExpiresUtc, 0, SYSUTCDATETIME(), 0);
            """;
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { sessionId, tenantId, userId, expiresUtc, ipAddress, userAgent }, cancellationToken: cancellationToken));
    }

    public async Task<bool> IsActiveApiSessionAsync(Guid sessionId, Guid tenantId, Guid userId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT COUNT(1) FROM IAM.UserSession
            WHERE SessionId = @SessionId AND TenantId = @TenantId AND UserId = @UserId
              AND SessionToken = CONCAT(N'API:', CONVERT(nvarchar(36), @SessionId))
              AND IsRevoked = 0 AND IsDeleted = 0 AND ExpiresDateUtc > SYSUTCDATETIME();
            """;
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.ExecuteScalarAsync<int>(new CommandDefinition(sql, new { sessionId, tenantId, userId }, cancellationToken: cancellationToken)) == 1;
    }

    public async Task<UserSessionDto?> GetByIdAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT s.SessionId, s.TenantId, s.UserId, u.FullName AS UserFullName, u.Email AS UserEmail,
                   s.DeviceType, s.UserAgent, s.IpAddress, s.LoginDateUtc, s.LastActivityDateUtc,
                   s.ExpiresDateUtc, s.IsRevoked, s.RevokedDateUtc, s.RevokedReason, s.CreatedDateUtc
            FROM IAM.UserSession s
            LEFT JOIN IAM.[User] u ON u.UserId = s.UserId AND u.TenantId = s.TenantId
            WHERE s.SessionId = @SessionId AND s.IsDeleted = 0
            """;
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleOrDefaultAsync<UserSessionDto>(
            new CommandDefinition(sql, new { SessionId = sessionId }, cancellationToken: cancellationToken));
    }

    public async Task<PagedResult<UserSessionDto>> SearchAsync(Guid tenantId, Guid? userId, string? searchTerm, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        const string sql = """
            ;WITH Cte AS (
                SELECT s.SessionId, s.TenantId, s.UserId, u.FullName AS UserFullName, u.Email AS UserEmail,
                       s.DeviceType, s.UserAgent, s.IpAddress, s.LoginDateUtc, s.LastActivityDateUtc,
                       s.ExpiresDateUtc, s.IsRevoked, s.RevokedDateUtc, s.RevokedReason, s.CreatedDateUtc
                FROM IAM.UserSession s
                LEFT JOIN IAM.[User] u ON u.UserId = s.UserId AND u.TenantId = s.TenantId
                WHERE s.TenantId = @TenantId AND s.IsDeleted = 0
                  AND (@UserId IS NULL OR s.UserId = @UserId)
                  AND (@SearchTerm IS NULL OR u.FullName   LIKE '%' + @SearchTerm + '%'
                                          OR u.Email      LIKE '%' + @SearchTerm + '%'
                                          OR s.IpAddress  LIKE '%' + @SearchTerm + '%'
                                          OR s.UserAgent  LIKE '%' + @SearchTerm + '%'
                                          OR s.DeviceType LIKE '%' + @SearchTerm + '%')
            )
            SELECT * FROM Cte ORDER BY LoginDateUtc DESC
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;
            SELECT COUNT(1)
            FROM IAM.UserSession s
            LEFT JOIN IAM.[User] u ON u.UserId = s.UserId AND u.TenantId = s.TenantId
            WHERE s.TenantId = @TenantId AND s.IsDeleted = 0
              AND (@UserId IS NULL OR s.UserId = @UserId)
              AND (@SearchTerm IS NULL OR u.FullName   LIKE '%' + @SearchTerm + '%'
                                      OR u.Email      LIKE '%' + @SearchTerm + '%'
                                      OR s.IpAddress  LIKE '%' + @SearchTerm + '%'
                                      OR s.UserAgent  LIKE '%' + @SearchTerm + '%'
                                      OR s.DeviceType LIKE '%' + @SearchTerm + '%');
            """;
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(
            new CommandDefinition(sql, new { TenantId = tenantId, UserId = userId, SearchTerm = searchTerm, Offset = (pageNumber - 1) * pageSize, PageSize = pageSize },
                cancellationToken: cancellationToken));
        var items = (await multi.ReadAsync<UserSessionDto>()).AsList();
        var total = await multi.ReadSingleAsync<int>();
        return new PagedResult<UserSessionDto> { Items = items, TotalCount = total, PageNumber = pageNumber, PageSize = pageSize };
    }

    public async Task<bool> RevokeAsync(Guid tenantId, Guid sessionId, string? reason = null, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE IAM.UserSession
            SET IsRevoked = 1,
                RevokedDateUtc = COALESCE(RevokedDateUtc, SYSUTCDATETIME()),
                RevokedReason = COALESCE(@Reason, RevokedReason, N'Revoked by Tenant Admin')
            WHERE TenantId = @TenantId AND SessionId = @SessionId AND IsDeleted = 0;
            """;
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.ExecuteAsync(new CommandDefinition(sql, new { TenantId = tenantId, SessionId = sessionId, Reason = reason }, cancellationToken: cancellationToken)) == 1;
    }

    public async Task RevokeAllAsync(Guid tenantId, Guid? userId = null, string? reason = null, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE IAM.UserSession
            SET IsRevoked = 1,
                RevokedDateUtc = COALESCE(RevokedDateUtc, SYSUTCDATETIME()),
                RevokedReason = COALESCE(@Reason, N'Revoked by Tenant Admin')
            WHERE TenantId = @TenantId
              AND (@UserId IS NULL OR UserId = @UserId)
              AND IsRevoked = 0
              AND ExpiresDateUtc > SYSUTCDATETIME()
              AND IsDeleted = 0;
            """;
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { TenantId = tenantId, UserId = userId, Reason = reason }, cancellationToken: cancellationToken));
    }
}
