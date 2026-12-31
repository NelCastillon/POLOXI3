using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.PortalConfig;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class PortalConfigRepository : IPortalConfigRepository
{
    private readonly ISqlConnectionFactory _cf;
    public PortalConfigRepository(ISqlConnectionFactory cf) => _cf = cf;

    private const string Cols = "PortalConfigItemId, TenantId, Kind, Code, Name, Category, Description, ConfigurationJson, IsActive, SortOrder, CreatedDateUtc";

    public async Task<PortalConfigItemDto?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct = default)
    {
        using var cn = await _cf.CreateOpenConnectionAsync(ct);
        return await cn.QuerySingleOrDefaultAsync<PortalConfigItemDto>(new CommandDefinition($"SELECT {Cols} FROM Portal.PortalConfigItem WHERE PortalConfigItemId=@Id AND TenantId=@TenantId AND IsDeleted=0;", new { Id = id, TenantId = tenantId }, cancellationToken: ct));
    }

    public async Task<PagedResult<PortalConfigItemDto>> SearchAsync(Guid tenantId, string kind, string? searchTerm, int pageNumber = 1, int pageSize = 50, CancellationToken ct = default)
    {
        const string sql = @"
SELECT PortalConfigItemId, TenantId, Kind, Code, Name, Category, Description, ConfigurationJson, IsActive, SortOrder, CreatedDateUtc
FROM Portal.PortalConfigItem
WHERE TenantId=@TenantId AND Kind=@Kind AND IsDeleted=0
  AND (@SearchTerm='' OR Name LIKE '%'+@SearchTerm+'%' OR Code LIKE '%'+@SearchTerm+'%' OR Category LIKE '%'+@SearchTerm+'%')
ORDER BY SortOrder ASC, Name ASC
OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;

SELECT COUNT(1)
FROM Portal.PortalConfigItem
WHERE TenantId=@TenantId AND Kind=@Kind AND IsDeleted=0
  AND (@SearchTerm='' OR Name LIKE '%'+@SearchTerm+'%' OR Code LIKE '%'+@SearchTerm+'%' OR Category LIKE '%'+@SearchTerm+'%');";
        using var cn = await _cf.CreateOpenConnectionAsync(ct);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql, new { TenantId = tenantId, Kind = kind, SearchTerm = searchTerm ?? string.Empty, Offset = (Math.Max(pageNumber, 1) - 1) * pageSize, PageSize = pageSize }, cancellationToken: ct));
        return new() { Items = (await multi.ReadAsync<PortalConfigItemDto>()).AsList(), TotalCount = await multi.ReadSingleAsync<int>(), PageNumber = pageNumber, PageSize = pageSize };
    }

    public async Task<Guid> CreateAsync(CreatePortalConfigItemRequest r, CancellationToken ct = default)
    {
        const string sql = @"INSERT INTO Portal.PortalConfigItem (PortalConfigItemId,TenantId,Kind,Code,Name,Category,Description,ConfigurationJson,SortOrder,IsActive,IsDeleted,CreatedDateUtc) VALUES (@Id,@TenantId,@Kind,@Code,@Name,@Category,@Description,@ConfigurationJson,@SortOrder,1,0,GETUTCDATE());";
        var id = Guid.NewGuid();
        using var cn = await _cf.CreateOpenConnectionAsync(ct);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, r.TenantId, r.Kind, r.Code, r.Name, r.Category, r.Description, r.ConfigurationJson, r.SortOrder }, cancellationToken: ct));
        return id;
    }

    public async Task<bool> UpdateAsync(Guid tenantId, Guid id, UpdatePortalConfigItemRequest r, CancellationToken ct = default)
    {
        const string sql = @"UPDATE Portal.PortalConfigItem SET Code=@Code,Name=@Name,Category=@Category,Description=@Description,ConfigurationJson=@ConfigurationJson,IsActive=@IsActive,SortOrder=@SortOrder,ModifiedDateUtc=SYSUTCDATETIME() WHERE PortalConfigItemId=@Id AND TenantId=@TenantId AND IsDeleted=0;";
        using var cn = await _cf.CreateOpenConnectionAsync(ct);
        return await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, TenantId = tenantId, r.Code, r.Name, r.Category, r.Description, r.ConfigurationJson, r.IsActive, r.SortOrder }, cancellationToken: ct)) == 1;
    }

    public async Task<bool> DeleteAsync(Guid tenantId, Guid id, CancellationToken ct = default)
    {
        using var cn = await _cf.CreateOpenConnectionAsync(ct);
        return await cn.ExecuteAsync(new CommandDefinition("UPDATE Portal.PortalConfigItem SET IsDeleted=1, ModifiedDateUtc=SYSUTCDATETIME() WHERE PortalConfigItemId=@Id AND TenantId=@TenantId AND IsDeleted=0;", new { Id = id, TenantId = tenantId }, cancellationToken: ct)) == 1;
    }
}
