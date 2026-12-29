using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class JournalEntryLineRepository : IJournalEntryLineRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;

    public JournalEntryLineRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    private const string SelectSql = """
SELECT l.JournalEntryLineId LineId,l.JournalEntryId,j.TenantId,l.ChartOfAccountId GLAccountId,l.DebitAmount,l.CreditAmount,l.Memo Description,l.[LineNo] LineOrder
FROM Finance.JournalEntryLine l JOIN Finance.JournalEntry j ON j.JournalEntryId=l.JournalEntryId AND j.IsDeleted=0
WHERE (l.TenantId IS NULL OR l.TenantId=j.TenantId)
""";

    public async Task<JournalEntryLineDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        const string sql = SelectSql + " AND l.JournalEntryLineId=@Id;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleOrDefaultAsync<JournalEntryLineDto>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyList<JournalEntryLineDto>> GetByJournalEntryIdAsync(Guid journalEntryId, CancellationToken cancellationToken = default)
    {
        const string sql = SelectSql + " AND l.JournalEntryId=@JournalEntryId ORDER BY l.[LineNo];";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return (await cn.QueryAsync<JournalEntryLineDto>(new CommandDefinition(sql, new { JournalEntryId = journalEntryId }, cancellationToken: cancellationToken))).AsList();
    }
}
