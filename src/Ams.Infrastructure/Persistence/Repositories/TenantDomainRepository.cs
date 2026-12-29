using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Tenants;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class TenantDomainRepository : ITenantDomainRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;
    public TenantDomainRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    private const string SelectColumns = """
        TenantDomainId, TenantId, DomainName, IsPrimary,
        SslStatusCode, VerificationStatusCode, VerificationToken,
        VerifiedDateUtc, RedirectTarget, SslExpiresDateUtc,
        IsActive, CreatedDateUtc, ModifiedDateUtc, CreatedByUserId
        """;

    public async Task<TenantDomainDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {SelectColumns} FROM Core.TenantDomain WHERE TenantDomainId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleOrDefaultAsync<TenantDomainDto>(
            new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<PagedResult<TenantDomainDto>> SearchByTenantAsync(Guid tenantId, string? searchTerm = null, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        var sql = $"""
            ;WITH Cte AS (
                SELECT {SelectColumns}
                FROM Core.TenantDomain
                WHERE TenantId = @TenantId AND IsDeleted = 0
                  AND (@SearchTerm IS NULL OR @SearchTerm = ''
                       OR DomainName LIKE '%' + @SearchTerm + '%')
            )
            SELECT * FROM Cte ORDER BY IsPrimary DESC, CreatedDateUtc DESC
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;
            SELECT COUNT(1) FROM Core.TenantDomain
            WHERE TenantId = @TenantId AND IsDeleted = 0
              AND (@SearchTerm IS NULL OR @SearchTerm = ''
                   OR DomainName LIKE '%' + @SearchTerm + '%');
            """;
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql,
            new { TenantId = tenantId, SearchTerm = searchTerm, Offset = (Math.Max(pageNumber, 1) - 1) * pageSize, PageSize = pageSize },
            cancellationToken: cancellationToken));
        var items = (await multi.ReadAsync<TenantDomainDto>()).AsList();
        var total = await multi.ReadSingleAsync<int>();
        return new PagedResult<TenantDomainDto> { Items = items, TotalCount = total, PageNumber = pageNumber, PageSize = pageSize };
    }

    public async Task<PagedResult<TenantDomainDto>> SearchAllAsync(string? searchTerm = null, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        var sql = """
            ;WITH Cte AS (
                SELECT d.TenantDomainId, d.TenantId, d.DomainName, d.IsPrimary,
                       d.SslStatusCode, d.VerificationStatusCode, d.VerificationToken,
                       d.VerifiedDateUtc, d.RedirectTarget, d.SslExpiresDateUtc,
                       d.IsActive, d.CreatedDateUtc, d.ModifiedDateUtc, d.CreatedByUserId,
                       t.TenantName
                FROM Core.TenantDomain d
                INNER JOIN Core.Tenant t ON t.TenantId = d.TenantId
                WHERE d.IsDeleted = 0
                  AND (@SearchTerm IS NULL OR @SearchTerm = ''
                       OR d.DomainName LIKE '%' + @SearchTerm + '%'
                       OR t.TenantName LIKE '%' + @SearchTerm + '%')
            )
            SELECT * FROM Cte ORDER BY CreatedDateUtc DESC
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;
            SELECT COUNT(1) FROM Core.TenantDomain d
            INNER JOIN Core.Tenant t ON t.TenantId = d.TenantId
            WHERE d.IsDeleted = 0
              AND (@SearchTerm IS NULL OR @SearchTerm = ''
                   OR d.DomainName LIKE '%' + @SearchTerm + '%'
                   OR t.TenantName LIKE '%' + @SearchTerm + '%');
            """;
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql,
            new { SearchTerm = searchTerm, Offset = (Math.Max(pageNumber, 1) - 1) * pageSize, PageSize = pageSize },
            cancellationToken: cancellationToken));
        var items = (await multi.ReadAsync<TenantDomainDto>()).AsList();
        var total = await multi.ReadSingleAsync<int>();
        return new PagedResult<TenantDomainDto> { Items = items, TotalCount = total, PageNumber = pageNumber, PageSize = pageSize };
    }

    public async Task<Guid> CreateAsync(CreateTenantDomainRequest request, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(request.Notes))
            throw new System.ComponentModel.DataAnnotations.ValidationException("Domain notes are not supported by the database schema.");
        const string sql = """
            IF NOT EXISTS (SELECT 1 FROM Core.Tenant WITH (UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND IsDeleted=0)
                THROW 51000, 'Tenant not found.', 1;
            IF EXISTS (SELECT 1 FROM Core.TenantDomain WITH (UPDLOCK,HOLDLOCK) WHERE LOWER(DomainName)=@DomainName AND IsDeleted=0)
                THROW 51000, 'This hostname is already registered.', 1;
            INSERT INTO Core.TenantDomain
                (TenantDomainId, TenantId, DomainName, IsPrimary,
                 SslStatusCode, VerificationStatusCode, VerificationToken,
                 RedirectTarget, IsActive, CreatedDateUtc, CreatedByUserId, IsDeleted)
            VALUES
                (@TenantDomainId, @TenantId, @DomainName, 0,
                 'None', 'Pending', @VerificationToken,
                 @RedirectTarget, 1, SYSUTCDATETIME(), @CreatedByUserId, 0);
            INSERT INTO Audit.AuditLog(TenantId,EntityName,EntityId,EventTypeCode,ActionName,PerformedByUserId)
            VALUES(@TenantId,'TenantDomain',@TenantDomainId,'Created','Registered custom domain',@CreatedByUserId);
            """;
        var id = Guid.NewGuid();
        var token = $"ams-verify={Guid.NewGuid():N}";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var tx = cn.BeginTransaction(System.Data.IsolationLevel.Serializable);
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            TenantDomainId    = id,
            request.TenantId,
            request.DomainName,
            request.IsPrimary,
            VerificationToken = token,
            request.RedirectTarget,
            request.CreatedByUserId,
        }, tx, cancellationToken: cancellationToken));
        tx.Commit();
        return id;
    }

    public async Task UpdateRedirectAsync(Guid id, string? redirectTarget, string? notes = null, CancellationToken cancellationToken = default, Guid? actorUserId = null)
    {
        if (!string.IsNullOrWhiteSpace(notes))
            throw new System.ComponentModel.DataAnnotations.ValidationException("Domain notes are not supported by the database schema.");
        const string sql = """
            UPDATE Core.TenantDomain SET
                RedirectTarget  = @RedirectTarget,
                ModifiedDateUtc = SYSUTCDATETIME()
            WHERE TenantDomainId = @Id AND IsDeleted = 0;
            IF @@ROWCOUNT=0 THROW 51000, 'Domain not found.', 1;
            INSERT INTO Audit.AuditLog(TenantId,EntityName,EntityId,EventTypeCode,ActionName,PerformedByUserId)
            SELECT TenantId,'TenantDomain',TenantDomainId,'Updated','Updated domain redirect',@ActorUserId FROM Core.TenantDomain WHERE TenantDomainId=@Id;
            """;
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var tx = cn.BeginTransaction();
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, RedirectTarget = redirectTarget, ActorUserId = actorUserId }, tx, cancellationToken: cancellationToken));
        tx.Commit();
    }

    public async Task SetPrimaryAsync(Guid tenantId, Guid domainId, CancellationToken cancellationToken = default, Guid? actorUserId = null)
    {
        const string sql = """
            IF NOT EXISTS (SELECT 1 FROM Core.TenantDomain WITH (UPDLOCK,HOLDLOCK)
                WHERE TenantId=@TenantId AND TenantDomainId=@DomainId AND IsDeleted=0 AND IsActive=1 AND VerificationStatusCode='Verified')
                THROW 51000, 'Only a verified domain belonging to this tenant can be primary.', 1;
            UPDATE Core.TenantDomain SET IsPrimary = 0, ModifiedDateUtc = SYSUTCDATETIME()
            WHERE TenantId = @TenantId AND IsDeleted = 0;
            UPDATE Core.TenantDomain SET IsPrimary = 1, ModifiedDateUtc = SYSUTCDATETIME()
            WHERE TenantId=@TenantId AND TenantDomainId = @DomainId AND IsDeleted = 0;
            UPDATE Core.Tenant SET PrimaryDomain=(SELECT DomainName FROM Core.TenantDomain WHERE TenantId=@TenantId AND TenantDomainId=@DomainId), ModifiedDateUtc=SYSUTCDATETIME()
            WHERE TenantId=@TenantId AND IsDeleted=0;
            INSERT INTO Audit.AuditLog(TenantId,EntityName,EntityId,EventTypeCode,ActionName,PerformedByUserId)
            VALUES(@TenantId,'TenantDomain',@DomainId,'Updated','Changed primary domain',@ActorUserId);
            """;
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var tx = cn.BeginTransaction(System.Data.IsolationLevel.Serializable);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { TenantId = tenantId, DomainId = domainId, ActorUserId = actorUserId }, tx, cancellationToken: cancellationToken));
        tx.Commit();
    }

    public async Task VerifyAsync(Guid id, CancellationToken cancellationToken = default, Guid? actorUserId = null)
    {
        const string sql = """
            UPDATE Core.TenantDomain SET
                VerificationStatusCode = 'Verified',
                VerifiedDateUtc        = SYSUTCDATETIME(),
                ModifiedDateUtc        = SYSUTCDATETIME()
            WHERE TenantDomainId = @Id AND IsDeleted = 0;
            IF @@ROWCOUNT=0 THROW 51000, 'Domain not found.', 1;
            INSERT INTO Audit.AuditLog(TenantId,EntityName,EntityId,EventTypeCode,ActionName,PerformedByUserId)
            SELECT TenantId,'TenantDomain',TenantDomainId,'Updated','Verified public DNS ownership',@ActorUserId FROM Core.TenantDomain WHERE TenantDomainId=@Id;
            """;
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var tx = cn.BeginTransaction();
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, ActorUserId = actorUserId }, tx, cancellationToken: cancellationToken));
        tx.Commit();
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default, Guid? actorUserId = null)
    {
        const string sql = """
            UPDATE Core.TenantDomain SET IsDeleted = 1, IsActive=0, ModifiedDateUtc = SYSUTCDATETIME()
            WHERE TenantDomainId = @Id AND IsDeleted = 0 AND IsPrimary=0;
            IF @@ROWCOUNT=0 THROW 51000, 'Domain missing or primary. Select another primary domain before removal.', 1;
            INSERT INTO Audit.AuditLog(TenantId,EntityName,EntityId,EventTypeCode,ActionName,PerformedByUserId)
            SELECT TenantId,'TenantDomain',TenantDomainId,'Deleted','Removed domain registration',@ActorUserId FROM Core.TenantDomain WHERE TenantDomainId=@Id;
            """;
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var tx = cn.BeginTransaction();
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, ActorUserId = actorUserId }, tx, cancellationToken: cancellationToken));
        tx.Commit();
    }
}
