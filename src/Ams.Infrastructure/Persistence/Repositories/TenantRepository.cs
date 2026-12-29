using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Tenants;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class TenantRepository : ITenantRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;
    public TenantRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    private const string SelectColumns = @"
        TenantId, TenantCode, TenantName, StatusCode, PlanCode,
        RegionCode, IsolationMode, PrimaryDomain, ActiveUsers,
        IsActive, Locale, CurrencyCode,
        TimeZoneId, CreatedDateUtc, GoLiveDateUtc,
        (SELECT TOP(1) p.LegalName FROM Agency.Profile p
         WHERE p.TenantId=Core.Tenant.TenantId AND p.IsDeleted=0 ORDER BY p.CreatedDateUtc DESC) AS LegalName";

    public async Task<TenantDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {SelectColumns} FROM Core.Tenant WHERE TenantId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleOrDefaultAsync<TenantDto>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<PagedResult<TenantDto>> SearchAsync(string? searchTerm, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        var sql = $@"
;WITH Cte AS (
    SELECT {SelectColumns}
    FROM Core.Tenant
    WHERE IsDeleted = 0
      AND (@SearchTerm IS NULL OR @SearchTerm = ''
           OR TenantName LIKE '%' + @SearchTerm + '%'
            OR TenantCode LIKE '%' + @SearchTerm + '%'
            OR PrimaryDomain LIKE '%' + @SearchTerm + '%'
            OR CONVERT(nvarchar(36), TenantId) = @SearchTerm
            OR EXISTS (SELECT 1 FROM Agency.Profile p WHERE p.TenantId=Core.Tenant.TenantId AND p.IsDeleted=0 AND p.LegalName LIKE '%' + @SearchTerm + '%')
            OR EXISTS (
                SELECT 1
                FROM Core.TenantDomain d
                WHERE d.TenantId = Core.Tenant.TenantId
                  AND d.IsDeleted = 0
                  AND d.IsActive = 1
                  AND d.DomainName LIKE '%' + @SearchTerm + '%'
            ))
)
SELECT * FROM Cte ORDER BY CreatedDateUtc DESC, TenantId OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;
SELECT COUNT(1) FROM Core.Tenant
WHERE IsDeleted = 0
  AND (@SearchTerm IS NULL OR @SearchTerm = ''
       OR TenantName LIKE '%' + @SearchTerm + '%'
        OR TenantCode LIKE '%' + @SearchTerm + '%'
        OR PrimaryDomain LIKE '%' + @SearchTerm + '%'
        OR CONVERT(nvarchar(36), TenantId) = @SearchTerm
        OR EXISTS (SELECT 1 FROM Agency.Profile p WHERE p.TenantId=Core.Tenant.TenantId AND p.IsDeleted=0 AND p.LegalName LIKE '%' + @SearchTerm + '%')
        OR EXISTS (
            SELECT 1
            FROM Core.TenantDomain d
            WHERE d.TenantId = Core.Tenant.TenantId
              AND d.IsDeleted = 0
              AND d.IsActive = 1
              AND d.DomainName LIKE '%' + @SearchTerm + '%'
        ));";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql,
            new { SearchTerm = searchTerm, Offset = (Math.Max(pageNumber, 1) - 1) * pageSize, PageSize = pageSize },
            cancellationToken: cancellationToken));
        var items = (await multi.ReadAsync<TenantDto>()).AsList();
        var total = await multi.ReadSingleAsync<int>();
        return new PagedResult<TenantDto> { Items = items, TotalCount = total, PageNumber = pageNumber, PageSize = pageSize };
    }

    public async Task<Guid> CreateAsync(CreateTenantRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;

INSERT INTO Core.Tenant
    (TenantId, TenantCode, TenantName, StatusCode, PlanCode,
     RegionCode, IsolationMode, PrimaryDomain,
     Locale, CurrencyCode, TimeZoneId, IsActive,
     CreatedDateUtc, CreatedByUserId, GoLiveDateUtc, IsDeleted)
VALUES
    (@TenantId, @TenantCode, @TenantName, 'Provisioning', @PlanCode,
     @RegionCode, @IsolationMode, @PrimaryDomain,
     @Locale, @CurrencyCode, @TimeZoneId, 0,
     GETUTCDATE(), @CreatedByUserId, @GoLiveDateUtc, 0);

COMMIT TRANSACTION;";
        var id = Guid.NewGuid();
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            TenantId      = id,
            request.TenantCode,
            request.TenantName,
            request.PlanCode,
            request.RegionCode,
            request.IsolationMode,
            request.PrimaryDomain,
            request.Locale,
            request.CurrencyCode,
            request.TimeZoneId,
            request.GoLiveDateUtc,
            request.CreatedByUserId,
        }, cancellationToken: cancellationToken));
        return id;
    }

    private const string ReadinessSql = """
SELECT N'Tenant is terminated and cannot be reactivated.' WHERE EXISTS
    (SELECT 1 FROM Core.Tenant WHERE TenantId=@Id AND StatusCode=N'Terminated')
UNION ALL SELECT N'Verified onboarding administrator invitation has not been accepted.' WHERE EXISTS
    (SELECT 1 FROM Core.TenantOnboardingRequest WHERE ProvisionedTenantId=@Id AND IsDeleted=0)
    AND NOT EXISTS(SELECT 1 FROM Core.TenantAdministratorInvitation i JOIN Core.TenantOnboardingRequest r
        ON r.RequestId=i.RequestId AND r.ProvisionedTenantId=i.TenantId
        WHERE i.TenantId=@Id AND i.AcceptedDateUtc IS NOT NULL AND i.AcceptedUserId IS NOT NULL
        AND i.IsDeleted=0 AND r.IsDeleted=0 AND r.StatusCode=N'Approved' AND r.VerifiedDateUtc IS NOT NULL)
UNION ALL SELECT N'Only shared-database tenancy is supported.' WHERE EXISTS
    (SELECT 1 FROM Core.Tenant WHERE TenantId=@Id AND IsolationMode<>N'Shared')
UNION ALL SELECT N'Agency profile is missing.' WHERE NOT EXISTS
    (SELECT 1 FROM Agency.AgencyProfile WHERE TenantId=@Id AND IsDeleted=0)
UNION ALL SELECT N'Active branch is missing.' WHERE NOT EXISTS
    (SELECT 1 FROM Agency.Branch WHERE TenantId=@Id AND IsActive=1 AND IsDeleted=0)
UNION ALL SELECT N'Active administrator with password credentials and a current tenant-admin role is missing.' WHERE NOT EXISTS
    (SELECT 1 FROM IAM.[User] u JOIN IAM.UserRole ur ON ur.UserId=u.UserId AND ur.TenantId=u.TenantId
     JOIN IAM.Role r ON r.RoleId=ur.RoleId AND (r.TenantId=u.TenantId OR r.TenantId IS NULL)
     WHERE u.TenantId=@Id AND u.IsActive=1 AND u.IsDeleted=0 AND u.StatusCode=N'Active'
     AND u.IsLocked=0 AND u.IsLockedOut=0 AND NULLIF(u.PasswordHash,N'') IS NOT NULL AND NULLIF(u.PasswordSalt,N'') IS NOT NULL
     AND (u.AccountExpirationDateUtc IS NULL OR u.AccountExpirationDateUtc>SYSUTCDATETIME())
     AND ur.IsActive=1 AND ur.IsDeleted=0 AND ur.EffectiveStartDateUtc<=SYSUTCDATETIME()
     AND (ur.EffectiveEndDateUtc IS NULL OR ur.EffectiveEndDateUtc>SYSUTCDATETIME())
     AND r.RoleCode=N'TENANT_ADMIN' AND r.IsActive=1 AND r.IsDeleted=0)
UNION ALL SELECT N'Normalized document configuration is missing or has foreign relationships.' WHERE NOT EXISTS
    (SELECT 1 FROM DMS.DocumentGroup g JOIN DMS.DocumentKind k ON k.DocumentKindId=g.DocumentKindId AND k.TenantId=g.TenantId
     JOIN DMS.DocumentCategory c ON c.DocumentCategoryId=g.CategoryId AND c.TenantId=g.TenantId AND c.DocumentKindId=k.DocumentKindId
     WHERE g.TenantId=@Id AND g.IsActive=1 AND g.IsDeleted=0 AND k.IsActive=1 AND k.IsDeleted=0 AND c.IsActive=1 AND c.IsDeleted=0)
UNION ALL SELECT N'Active mapped intake coverage configuration is missing.' WHERE NOT EXISTS
    (SELECT 1 FROM Submissions.IntakeCoverageDefinition WHERE TenantId=@Id AND IsActive=1 AND IsDeleted=0 AND LobId IS NOT NULL)
UNION ALL SELECT N'Bind workflow configuration procedure is missing.' WHERE OBJECT_ID(N'Submissions.EnsureTenantBindWorkflowConfiguration',N'P') IS NULL
UNION ALL SELECT N'Bind workflow status configuration is missing.' WHERE NOT EXISTS
    (SELECT 1 FROM Submissions.PolicyBindStatus WHERE TenantId=@Id AND IsActive=1 AND IsDeleted=0);
""";

    public async Task<TenantReadinessDto?> GetReadinessAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var exists = await cn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(1) FROM Core.Tenant WHERE TenantId=@Id AND IsDeleted=0", new { Id = id }, cancellationToken: cancellationToken));
        if (exists == 0) return null;
        var blockers = (await cn.QueryAsync<string>(new CommandDefinition(ReadinessSql, new { Id = id }, cancellationToken: cancellationToken))).AsList();
        return new(id, blockers);
    }

    public async Task UpdateAsync(Guid id, UpdateTenantRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
UPDATE Core.Tenant SET
    TenantName    = @TenantName,
    PlanCode      = @PlanCode,
    RegionCode    = @RegionCode,
    IsolationMode = @IsolationMode,
    PrimaryDomain = @PrimaryDomain,
    Locale        = @Locale,
    CurrencyCode  = @CurrencyCode,
    TimeZoneId    = @TimeZoneId,
    GoLiveDateUtc = @GoLiveDateUtc,
    ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ModifiedByUserId
WHERE TenantId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            Id            = id,
            request.TenantName,
            request.PlanCode,
            request.RegionCode,
            request.IsolationMode,
            request.PrimaryDomain,
            request.Locale,
            request.CurrencyCode,
            request.TimeZoneId,
            request.GoLiveDateUtc,
            request.ModifiedByUserId,
        }, cancellationToken: cancellationToken));
    }

    public async Task SetStatusAsync(Guid id, string statusCode, Guid? modifiedByUserId = null, CancellationToken cancellationToken = default)
    {
        if (statusCode is not ("Active" or "Suspended" or "Terminated"))
            throw new System.ComponentModel.DataAnnotations.ValidationException("Unsupported tenant lifecycle action.");
        const string sql = @"
UPDATE Core.Tenant SET
    StatusCode = @StatusCode,
    IsActive   = CASE WHEN @StatusCode = 'Active' THEN 1 ELSE 0 END,
    ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ModifiedByUserId
WHERE TenantId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = cn.BeginTransaction(System.Data.IsolationLevel.Serializable);
        var currentStatus = await cn.QuerySingleOrDefaultAsync<string>(new CommandDefinition("SELECT StatusCode FROM Core.Tenant WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@Id AND IsDeleted=0", new { Id = id }, transaction, cancellationToken: cancellationToken));
        if (currentStatus is null) throw new System.ComponentModel.DataAnnotations.ValidationException("Tenant was not found.");
        if (currentStatus == "Terminated" && statusCode != "Terminated")
            throw new System.ComponentModel.DataAnnotations.ValidationException("Terminated tenants cannot change lifecycle state.");
        if (currentStatus == "Provisioning" && statusCode == "Suspended")
            throw new System.ComponentModel.DataAnnotations.ValidationException("Provisioning tenants cannot be suspended before onboarding approval.");
        if (statusCode == "Active")
        {
            var blockers = (await cn.QueryAsync<string>(new CommandDefinition(ReadinessSql, new { Id = id }, transaction, cancellationToken: cancellationToken))).AsList();
            if (blockers.Count > 0)
                throw new System.ComponentModel.DataAnnotations.ValidationException($"Tenant activation blocked: {string.Join(" ", blockers)}");
        }
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, StatusCode = statusCode, ModifiedByUserId = modifiedByUserId }, transaction, cancellationToken: cancellationToken));
        await cn.ExecuteAsync(new CommandDefinition("INSERT Audit.AuditLog(TenantId,EntityName,EntityId,EventTypeCode,ActionName,PerformedByUserId) VALUES(@Id,N'Tenant',@Id,N'Update',@Action,@Actor)", new { Id = id, Action = $"Tenant lifecycle {currentStatus} → {statusCode}", Actor = modifiedByUserId }, transaction, cancellationToken: cancellationToken));
        transaction.Commit();
    }
}
