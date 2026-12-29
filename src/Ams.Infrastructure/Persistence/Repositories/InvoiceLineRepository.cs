using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class InvoiceLineRepository : IInvoiceLineRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;
    public InvoiceLineRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    private const string SelectSql = """
SELECT l.InvoiceLineId,i.TenantId,l.InvoiceId,l.[LineNo] LineOrder,l.ItemCode,l.LineDescription Description,l.Quantity,l.UnitPrice,l.LineAmount LineTotal
FROM Billing.InvoiceLine l JOIN Billing.Invoice i ON i.InvoiceId=l.InvoiceId AND i.IsDeleted=0
WHERE l.IsDeleted=0 AND (l.TenantId IS NULL OR l.TenantId=i.TenantId)
""";

    public async Task<InvoiceLineDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        const string sql = SelectSql + " AND l.InvoiceLineId=@Id;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleOrDefaultAsync<InvoiceLineDto>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<PagedResult<InvoiceLineDto>> SearchAsync(Guid tenantId, string? searchTerm, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        const string predicate = " AND i.TenantId=@TenantId AND (@SearchTerm IS NULL OR @SearchTerm='' OR l.LineDescription LIKE '%' + @SearchTerm + '%' OR l.ItemCode LIKE '%' + @SearchTerm + '%')";
        const string sql = SelectSql + predicate + " ORDER BY i.CreatedDateUtc DESC,l.InvoiceId,l.[LineNo] OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;"
            + " SELECT COUNT(*) FROM Billing.InvoiceLine l JOIN Billing.Invoice i ON i.InvoiceId=l.InvoiceId AND i.IsDeleted=0 WHERE l.IsDeleted=0 AND (l.TenantId IS NULL OR l.TenantId=i.TenantId)" + predicate + ";";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql, new { TenantId = tenantId, SearchTerm = searchTerm, Offset = (Math.Max(pageNumber, 1) - 1) * pageSize, PageSize = pageSize }, cancellationToken: cancellationToken));
        var items = (await multi.ReadAsync<InvoiceLineDto>()).AsList();
        var total = await multi.ReadSingleAsync<int>();
        return new PagedResult<InvoiceLineDto> { Items = items, TotalCount = total, PageNumber = pageNumber, PageSize = pageSize };
    }
}
