using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Iam;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class UserRoleRepository : IUserRoleRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;
    public UserRoleRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    public async Task<PagedResult<UserRoleDto>> SearchAsync(Guid tenantId, Guid? userId, Guid? roleId, bool? isActive, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        const string sql = @"
;WITH Cte AS (
    SELECT ur.UserRoleId, ur.TenantId, ur.UserId, u.FullName AS UserFullName, u.UserName,
           ur.RoleId, r.RoleName, r.RoleCode,
           ab.FullName AS AssignedByFullName, ur.AssignedDateUtc,
           ur.EffectiveStartDateUtc, ur.EffectiveEndDateUtc, ur.IsActive,
           ur.CreatedDateUtc, ur.ModifiedDateUtc
    FROM IAM.UserRole ur
    JOIN IAM.[User] u ON u.UserId = ur.UserId
    JOIN IAM.Role r ON r.RoleId = ur.RoleId
    LEFT JOIN IAM.[User] ab ON ab.UserId = ur.AssignedByUserId
    WHERE ur.TenantId = @TenantId AND ur.IsDeleted = 0
      AND (@UserId IS NULL OR ur.UserId = @UserId)
      AND (@RoleId IS NULL OR ur.RoleId = @RoleId)
      AND (@IsActive IS NULL OR ur.IsActive = @IsActive)
)
SELECT * FROM Cte ORDER BY AssignedDateUtc DESC
OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;
SELECT COUNT(1) FROM IAM.UserRole ur
WHERE ur.TenantId = @TenantId AND ur.IsDeleted = 0
  AND (@UserId IS NULL OR ur.UserId = @UserId)
  AND (@RoleId IS NULL OR ur.RoleId = @RoleId)
  AND (@IsActive IS NULL OR ur.IsActive = @IsActive);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql, new { TenantId = tenantId, UserId = userId, RoleId = roleId, IsActive = isActive, Offset = (Math.Max(pageNumber, 1) - 1) * pageSize, PageSize = pageSize }, cancellationToken: cancellationToken));
        var items = (await multi.ReadAsync<UserRoleDto>()).AsList();
        var total = await multi.ReadSingleAsync<int>();
        return new PagedResult<UserRoleDto> { Items = items, TotalCount = total, PageNumber = pageNumber, PageSize = pageSize };
    }

    public async Task<Guid> AssignAsync(AssignUserRoleRequest request, CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid();
        const string sql = @"INSERT INTO IAM.UserRole
    (UserRoleId, TenantId, UserId, RoleId, AssignedByUserId, AssignedDateUtc,
     EffectiveStartDateUtc, EffectiveEndDateUtc, IsActive,
     Source, Reason, ApproverId, ScopeTypeCode, ScopeValue,
     CreatedDateUtc, IsDeleted)
VALUES
    (@UserRoleId, @TenantId, @UserId, @RoleId, @AssignedByUserId, GETUTCDATE(),
     COALESCE(@EffectiveStartDateUtc, SYSUTCDATETIME()), @EffectiveEndDateUtc, 1,
     @Source, @Reason, @ApproverId, @ScopeTypeCode, @ScopeValue,
     GETUTCDATE(), 0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            UserRoleId = id, request.TenantId, request.UserId, request.RoleId,
            request.AssignedByUserId, request.EffectiveStartDateUtc, request.EffectiveEndDateUtc,
            request.Source, request.Reason, request.ApproverId,
            request.ScopeTypeCode, request.ScopeValue
        }, cancellationToken: cancellationToken));
        return id;
    }

    public async Task<bool> CanManageAssignmentAsync(Guid tenantId, Guid userRoleId, CancellationToken cancellationToken = default)
    {
        const string sql = """
SELECT CAST(CASE WHEN EXISTS (
    SELECT 1 FROM IAM.UserRole ur
    JOIN IAM.[User] u ON u.UserId=ur.UserId AND u.TenantId=ur.TenantId AND u.IsDeleted=0
    JOIN IAM.Role r ON r.RoleId=ur.RoleId AND (r.TenantId=ur.TenantId OR r.TenantId IS NULL) AND r.IsDeleted=0
    WHERE ur.TenantId=@tenantId AND ur.UserRoleId=@userRoleId AND ur.IsDeleted=0
      AND UPPER(LTRIM(RTRIM(r.RoleCode))) NOT IN (N'SYSTEM_ADMIN', N'TENANT_ADMIN')
) THEN 1 ELSE 0 END AS BIT);
""";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.ExecuteScalarAsync<bool>(new CommandDefinition(sql, new { tenantId, userRoleId }, cancellationToken: cancellationToken));
    }

    public async Task RevokeAsync(RevokeUserRoleRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = "UPDATE IAM.UserRole SET IsActive = 0, IsDeleted = 1, Reason = @Reason, ModifiedByUserId = @RevokedByUserId, ModifiedDateUtc = GETUTCDATE() WHERE UserRoleId = @UserRoleId;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { request.UserRoleId, request.RevokedByUserId, request.Reason }, cancellationToken: cancellationToken));
    }

    public async Task RemoveAsync(RemoveRoleAssignmentRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = "UPDATE IAM.UserRole SET IsActive = 0, IsDeleted = 1, Reason = @Reason, ModifiedByUserId = @RemovedByUserId, ModifiedDateUtc = GETUTCDATE() WHERE UserRoleId = @UserRoleId;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { request.UserRoleId, request.RemovedByUserId, request.Reason }, cancellationToken: cancellationToken));
    }

    public async Task ApproveAsync(ApproveRoleAssignmentRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"UPDATE IAM.UserRole
SET IsActive = 1, ApproverId = @ApprovedByUserId, ApprovedDateUtc = GETUTCDATE(),
    Reason = COALESCE(@Reason, Reason),
    ModifiedByUserId = @ApprovedByUserId, ModifiedDateUtc = GETUTCDATE()
WHERE UserRoleId = @UserRoleId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { request.UserRoleId, request.ApprovedByUserId, request.Reason }, cancellationToken: cancellationToken));
    }

    public async Task ExtendAsync(ExtendRoleAssignmentRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"UPDATE IAM.UserRole
SET EffectiveEndDateUtc = @NewEndDateUtc, Reason = @Reason,
    ModifiedByUserId = @ExtendedByUserId, ModifiedDateUtc = GETUTCDATE()
WHERE UserRoleId = @UserRoleId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { request.UserRoleId, request.NewEndDateUtc, request.Reason, request.ExtendedByUserId }, cancellationToken: cancellationToken));
    }

    public async Task<IEnumerable<EffectivePermissionDto>> GetEffectivePermissionsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        const string sql = """
DECLARE @Now DATETIME2=SYSUTCDATETIME();
WITH Target AS (
    SELECT UserId,TenantId FROM IAM.[User] WHERE UserId=@UserId AND IsDeleted=0
), Direct AS (
    SELECT p.PermissionCode,p.PermissionName,p.ResourceCode,p.ActionCode,up.IsGranted,up.ExpiresDateUtc
    FROM Target u JOIN IAM.UserPermission up ON up.UserId=u.UserId AND up.TenantId=u.TenantId AND up.IsDeleted=0
    JOIN IAM.Permission p ON p.PermissionId=up.PermissionId AND (p.TenantId=u.TenantId OR p.TenantId IS NULL) AND p.IsActive=1 AND p.IsDeleted=0
    WHERE (up.EffectiveStartDateUtc IS NULL OR up.EffectiveStartDateUtc<=@Now) AND (up.ExpiresDateUtc IS NULL OR up.ExpiresDateUtc>@Now)
), Grants AS (
    SELECT p.PermissionCode,p.PermissionName,p.ResourceCode,p.ActionCode,N'Role' GrantSource,r.RoleName,ur.EffectiveEndDateUtc ExpiresDateUtc
    FROM Target u JOIN IAM.UserRole ur ON ur.UserId=u.UserId AND ur.TenantId=u.TenantId AND ur.IsActive=1 AND ur.IsDeleted=0
    JOIN IAM.Role r ON r.RoleId=ur.RoleId AND (r.TenantId=u.TenantId OR r.TenantId IS NULL) AND r.IsActive=1 AND r.IsDeleted=0
    JOIN IAM.RolePermission rp ON rp.RoleId=r.RoleId AND (rp.TenantId=u.TenantId OR rp.TenantId IS NULL) AND rp.IsDeleted=0
    JOIN IAM.Permission p ON p.PermissionId=rp.PermissionId AND (p.TenantId=u.TenantId OR p.TenantId IS NULL) AND p.IsActive=1 AND p.IsDeleted=0
    WHERE ur.EffectiveStartDateUtc<=@Now AND (ur.EffectiveEndDateUtc IS NULL OR ur.EffectiveEndDateUtc>@Now)
    UNION
    SELECT PermissionCode,PermissionName,ResourceCode,ActionCode,N'Direct',NULL,ExpiresDateUtc FROM Direct WHERE IsGranted=1
)
SELECT @UserId UserId,g.* FROM Grants g
WHERE CHARINDEX(',', g.PermissionCode) = 0
  AND NOT EXISTS (SELECT 1 FROM Direct d WHERE d.PermissionCode=g.PermissionCode AND d.IsGranted=0);
""";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QueryAsync<EffectivePermissionDto>(new CommandDefinition(sql, new { UserId = userId }, cancellationToken: cancellationToken));
    }
}
