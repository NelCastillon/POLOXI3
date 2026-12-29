using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Finance;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class JournalEntryRepository : IJournalEntryRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;
    public JournalEntryRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    private const string SelectColumns = """
JournalEntryId, TenantId, EntryNumber, EntryDate, Description, TotalDebit, TotalCredit, StatusCode, CreatedDateUtc, SourceEventId,
CAST(CASE WHEN StatusCode=N'Posted' AND SourceEventId IS NULL AND PolicyId IS NULL AND PolicyTermId IS NULL AND (EntryTypeCode IS NULL OR EntryTypeCode=N'Manual') AND NOT EXISTS(SELECT 1 FROM Finance.JournalEntry r WHERE r.TenantId=Finance.JournalEntry.TenantId AND r.SourceEventId=Finance.JournalEntry.JournalEntryId AND r.EntryTypeCode=N'ManualReversal' AND r.IsDeleted=0) THEN 1 ELSE 0 END AS bit) CanReverse,
CAST(CASE WHEN StatusCode=N'Draft' AND SourceEventId IS NULL THEN 1 ELSE 0 END AS bit) CanEdit,
CAST(CASE WHEN StatusCode=N'Draft' AND SourceEventId IS NULL AND TotalDebit>0 AND TotalDebit=TotalCredit
    AND NOT EXISTS(SELECT 1 FROM Finance.AccountingPeriod p WHERE p.TenantId=Finance.JournalEntry.TenantId AND p.IsDeleted=0 AND Finance.JournalEntry.EntryDate BETWEEN p.StartDate AND p.EndDate AND p.StatusCode IN(N'Closed',N'Locked'))
    AND EXISTS(SELECT 1 FROM Finance.JournalEntryLine l WHERE l.JournalEntryId=Finance.JournalEntry.JournalEntryId AND l.TenantId=Finance.JournalEntry.TenantId)
    AND TotalDebit=(SELECT SUM(l.DebitAmount) FROM Finance.JournalEntryLine l WHERE l.JournalEntryId=Finance.JournalEntry.JournalEntryId AND l.TenantId=Finance.JournalEntry.TenantId)
    AND TotalCredit=(SELECT SUM(l.CreditAmount) FROM Finance.JournalEntryLine l WHERE l.JournalEntryId=Finance.JournalEntry.JournalEntryId AND l.TenantId=Finance.JournalEntry.TenantId)
    AND NOT EXISTS(SELECT 1 FROM Finance.JournalEntryLine l LEFT JOIN Finance.ChartOfAccount a ON a.ChartOfAccountId=l.ChartOfAccountId AND a.TenantId=Finance.JournalEntry.TenantId AND a.IsActive=1 AND a.IsPostable=1 AND a.IsDeleted=0
        WHERE l.JournalEntryId=Finance.JournalEntry.JournalEntryId AND (l.TenantId IS NULL OR l.TenantId<>Finance.JournalEntry.TenantId OR a.ChartOfAccountId IS NULL OR l.DebitAmount<0 OR l.CreditAmount<0 OR (l.DebitAmount>0 AND l.CreditAmount>0)))
    THEN 1 ELSE 0 END AS bit) CanPost
""";

    private async Task EnsureSchemaAndSeedAsync(Guid? tenantId = null, CancellationToken cancellationToken = default)
    {
        const string sql = @"
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'Finance') EXEC(N'CREATE SCHEMA Finance');

IF OBJECT_ID(N'Finance.JournalEntry', N'U') IS NULL
BEGIN
    CREATE TABLE Finance.JournalEntry
    (
        JournalEntryId  UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID() PRIMARY KEY,
        TenantId        UNIQUEIDENTIFIER NOT NULL,
        EntryNumber     NVARCHAR(50)     NOT NULL,
        EntryDate       DATE             NOT NULL,
        Description     NVARCHAR(1000)   NOT NULL,
        TotalDebit      DECIMAL(18, 2)   NOT NULL DEFAULT 0,
        TotalCredit     DECIMAL(18, 2)   NOT NULL DEFAULT 0,
        StatusCode      NVARCHAR(50)     NOT NULL DEFAULT N'Draft',
        CreatedDateUtc  DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
        CreatedByUserId UNIQUEIDENTIFIER NULL,
        ModifiedDateUtc DATETIME2        NULL,
        ModifiedByUserId UNIQUEIDENTIFIER NULL,
        IsDeleted       BIT              NOT NULL DEFAULT 0
    );
END
ELSE
BEGIN
    IF COL_LENGTH(N'Finance.JournalEntry', N'TenantId') IS NULL ALTER TABLE Finance.JournalEntry ADD TenantId UNIQUEIDENTIFIER NOT NULL CONSTRAINT DF_JournalEntry_TenantId DEFAULT '00000000-0000-0000-0000-000000000001';
    IF COL_LENGTH(N'Finance.JournalEntry', N'EntryNumber') IS NULL ALTER TABLE Finance.JournalEntry ADD EntryNumber NVARCHAR(50) NOT NULL CONSTRAINT DF_JournalEntry_EntryNumber DEFAULT N'JE-0000';
    IF COL_LENGTH(N'Finance.JournalEntry', N'EntryDate') IS NULL ALTER TABLE Finance.JournalEntry ADD EntryDate DATE NOT NULL CONSTRAINT DF_JournalEntry_EntryDate DEFAULT CONVERT(date, SYSUTCDATETIME());
    IF COL_LENGTH(N'Finance.JournalEntry', N'Description') IS NULL ALTER TABLE Finance.JournalEntry ADD Description NVARCHAR(1000) NOT NULL CONSTRAINT DF_JournalEntry_Description DEFAULT N'Journal entry';
    IF COL_LENGTH(N'Finance.JournalEntry', N'TotalDebit') IS NULL ALTER TABLE Finance.JournalEntry ADD TotalDebit DECIMAL(18, 2) NOT NULL CONSTRAINT DF_JournalEntry_TotalDebit DEFAULT 0;
    IF COL_LENGTH(N'Finance.JournalEntry', N'TotalCredit') IS NULL ALTER TABLE Finance.JournalEntry ADD TotalCredit DECIMAL(18, 2) NOT NULL CONSTRAINT DF_JournalEntry_TotalCredit DEFAULT 0;
    IF COL_LENGTH(N'Finance.JournalEntry', N'StatusCode') IS NULL ALTER TABLE Finance.JournalEntry ADD StatusCode NVARCHAR(50) NOT NULL CONSTRAINT DF_JournalEntry_StatusCode DEFAULT N'Draft';
    IF COL_LENGTH(N'Finance.JournalEntry', N'CreatedDateUtc') IS NULL ALTER TABLE Finance.JournalEntry ADD CreatedDateUtc DATETIME2 NOT NULL CONSTRAINT DF_JournalEntry_CreatedDateUtc DEFAULT SYSUTCDATETIME();
    IF COL_LENGTH(N'Finance.JournalEntry', N'CreatedByUserId') IS NULL ALTER TABLE Finance.JournalEntry ADD CreatedByUserId UNIQUEIDENTIFIER NULL;
    IF COL_LENGTH(N'Finance.JournalEntry', N'ModifiedDateUtc') IS NULL ALTER TABLE Finance.JournalEntry ADD ModifiedDateUtc DATETIME2 NULL;
    IF COL_LENGTH(N'Finance.JournalEntry', N'ModifiedByUserId') IS NULL ALTER TABLE Finance.JournalEntry ADD ModifiedByUserId UNIQUEIDENTIFIER NULL;
    IF COL_LENGTH(N'Finance.JournalEntry', N'IsDeleted') IS NULL ALTER TABLE Finance.JournalEntry ADD IsDeleted BIT NOT NULL CONSTRAINT DF_JournalEntry_IsDeleted DEFAULT 0;
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'Finance.JournalEntry') AND name = N'IX_JournalEntry_Tenant_Date')
    CREATE INDEX IX_JournalEntry_Tenant_Date ON Finance.JournalEntry(TenantId, EntryDate DESC, IsDeleted);

";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: cancellationToken));
    }

    public async Task<JournalEntryDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAndSeedAsync(cancellationToken: cancellationToken);
        const string sql = "SELECT " + SelectColumns + @"
FROM Finance.JournalEntry
WHERE JournalEntryId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleOrDefaultAsync<JournalEntryDto>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<PagedResult<JournalEntryDto>> SearchAsync(Guid tenantId, string? searchTerm, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAndSeedAsync(tenantId, cancellationToken);
        var searchPredicate = "EntryNumber LIKE '%' + @SearchTerm + '%' OR Description LIKE '%' + @SearchTerm + '%' OR StatusCode LIKE '%' + @SearchTerm + '%'";
        var sql = RepositorySql.BuildPagedSearchSql("Finance.JournalEntry", SelectColumns, searchPredicate, "EntryDate DESC");
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql, new { TenantId = tenantId, SearchTerm = searchTerm, Offset = (Math.Max(pageNumber, 1) - 1) * pageSize, PageSize = pageSize }, cancellationToken: cancellationToken));
        var items = (await multi.ReadAsync<JournalEntryDto>()).AsList();
        var total = await multi.ReadSingleAsync<int>();
        return new PagedResult<JournalEntryDto> { Items = items, TotalCount = total, PageNumber = pageNumber, PageSize = pageSize };
    }

    public async Task<Guid> CreateAsync(CreateJournalEntryRequest request, CancellationToken cancellationToken = default)
    {
        ValidateTotals(request);
        if (request.StatusCode != "Draft") throw new InvalidOperationException("Create a draft and add balanced GL lines before posting.");
        await EnsureSchemaAndSeedAsync(request.TenantId, cancellationToken);
        var id = Guid.NewGuid();
        const string sql = @"
INSERT INTO Finance.JournalEntry (JournalEntryId, TenantId, EntryNumber, EntryDate, Description, TotalDebit, TotalCredit, StatusCode, CreatedDateUtc, CreatedByUserId, ModifiedDateUtc, ModifiedByUserId, IsDeleted)
VALUES (@Id, @TenantId, @EntryNumber, @EntryDate, @Description, @TotalDebit, @TotalCredit, @StatusCode, SYSUTCDATETIME(), @CreatedByUserId, NULL, NULL, 0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.EntryNumber, request.EntryDate, request.Description, request.TotalDebit, request.TotalCredit, request.StatusCode, request.CreatedByUserId }, cancellationToken: cancellationToken));
        return id;
    }

    public async Task UpdateAsync(Guid id, UpdateJournalEntryRequest request, CancellationToken cancellationToken = default)
    {
        ValidateTotals(request);
        if (request.StatusCode is not ("Draft" or "Posted")) throw new InvalidOperationException("Only draft editing or validated posting is supported.");
        await EnsureSchemaAndSeedAsync(cancellationToken: cancellationToken);
        const string sql = @"
SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN;
IF NOT EXISTS(SELECT 1 FROM Finance.JournalEntry WITH(UPDLOCK,HOLDLOCK) WHERE JournalEntryId=@Id AND TenantId=@TenantId AND IsDeleted=0 AND StatusCode=N'Draft' AND SourceEventId IS NULL)
    THROW 52560,N'Only a manual draft journal in this tenant can be changed. Posted entries require a reversal.',1;
IF @StatusCode=N'Posted' AND EXISTS(SELECT 1 FROM Finance.AccountingPeriod WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND IsDeleted=0 AND @EntryDate BETWEEN StartDate AND EndDate AND StatusCode IN(N'Closed',N'Locked'))
    THROW 52562,N'Journal posting is not allowed in a closed or locked accounting period.',1;
IF @StatusCode=N'Posted' AND (@TotalDebit<=0 OR @TotalDebit<>@TotalCredit
    OR NOT EXISTS(SELECT 1 FROM Finance.JournalEntryLine WITH(UPDLOCK,HOLDLOCK) WHERE JournalEntryId=@Id AND TenantId=@TenantId)
    OR @TotalDebit<>(SELECT SUM(DebitAmount) FROM Finance.JournalEntryLine WHERE JournalEntryId=@Id AND TenantId=@TenantId)
    OR @TotalCredit<>(SELECT SUM(CreditAmount) FROM Finance.JournalEntryLine WHERE JournalEntryId=@Id AND TenantId=@TenantId)
    OR EXISTS(SELECT 1 FROM Finance.JournalEntryLine l LEFT JOIN Finance.ChartOfAccount a ON a.ChartOfAccountId=l.ChartOfAccountId AND a.TenantId=@TenantId AND a.IsActive=1 AND a.IsPostable=1 AND a.IsDeleted=0
        WHERE l.JournalEntryId=@Id AND (l.TenantId IS NULL OR l.TenantId<>@TenantId OR a.ChartOfAccountId IS NULL OR l.DebitAmount<0 OR l.CreditAmount<0 OR (l.DebitAmount>0 AND l.CreditAmount>0))))
    THROW 52561,N'Posting requires valid tenant GL lines whose balanced totals match the journal.',1;
UPDATE Finance.JournalEntry
SET EntryNumber = @EntryNumber,
    EntryDate = @EntryDate,
    Description = @Description,
    TotalDebit = @TotalDebit,
    TotalCredit = @TotalCredit,
    StatusCode = @StatusCode,
    ModifiedDateUtc = SYSUTCDATETIME(),
    ModifiedByUserId = @ModifiedByUserId
WHERE JournalEntryId = @Id AND TenantId = @TenantId AND IsDeleted = 0;
COMMIT;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.EntryNumber, request.EntryDate, request.Description, request.TotalDebit, request.TotalCredit, request.StatusCode, request.ModifiedByUserId }, cancellationToken: cancellationToken));
    }

    public async Task<Guid> ReverseAsync(Guid id, ReverseJournalEntryRequest request, CancellationToken cancellationToken = default)
    {
        if (id == Guid.Empty || request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 500 || request.ReversalDate == default)
            throw new InvalidOperationException("A journal, tenant, reversal date and reason are required.");
        const string sql = """
SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN;
DECLARE @Reversal uniqueidentifier,@Debit decimal(18,2),@Credit decimal(18,2),@OriginalDate date;
SELECT @Debit=TotalDebit,@Credit=TotalCredit,@OriginalDate=EntryDate FROM Finance.JournalEntry WITH(UPDLOCK,HOLDLOCK)
WHERE TenantId=@TenantId AND JournalEntryId=@id AND StatusCode=N'Posted' AND SourceEventId IS NULL AND PolicyId IS NULL AND PolicyTermId IS NULL AND (EntryTypeCode IS NULL OR EntryTypeCode=N'Manual') AND IsDeleted=0;
IF @Debit IS NULL THROW 52650,N'Only posted manual journals can be reversed here. Use the source workflow for generated entries.',1;
SELECT @Reversal=JournalEntryId FROM Finance.JournalEntry WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND SourceEventId=@id AND EntryTypeCode=N'ManualReversal' AND IsDeleted=0;
IF @Reversal IS NOT NULL BEGIN COMMIT; SELECT @Reversal; RETURN; END;
IF @ReversalDate<@OriginalDate OR EXISTS(SELECT 1 FROM Finance.AccountingPeriod WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND IsDeleted=0 AND @ReversalDate BETWEEN StartDate AND EndDate AND StatusCode IN(N'Closed',N'Locked'))
    THROW 52651,N'Reversal date must not precede the original entry or fall in a closed/locked period.',1;
IF @Debit<=0 OR @Debit<>@Credit OR @Debit<>(SELECT COALESCE(SUM(DebitAmount),0) FROM Finance.JournalEntryLine WHERE JournalEntryId=@id AND TenantId=@TenantId)
    OR @Credit<>(SELECT COALESCE(SUM(CreditAmount),0) FROM Finance.JournalEntryLine WHERE JournalEntryId=@id AND TenantId=@TenantId)
    OR EXISTS(SELECT 1 FROM Finance.JournalEntryLine l LEFT JOIN Finance.ChartOfAccount a ON a.ChartOfAccountId=l.ChartOfAccountId AND a.TenantId=@TenantId
        WHERE l.JournalEntryId=@id AND (l.TenantId IS NULL OR l.TenantId<>@TenantId OR a.ChartOfAccountId IS NULL OR l.PolicyId IS NOT NULL OR l.DebitAmount<0 OR l.CreditAmount<0 OR (l.DebitAmount>0 AND l.CreditAmount>0)))
    THROW 52652,N'Original journal lines must be balanced and tenant-aligned before reversal.',1;
SET @Reversal=NEWID();
INSERT Finance.JournalEntry(JournalEntryId,TenantId,EntryNumber,EntryDate,Description,TotalDebit,TotalCredit,StatusCode,CreatedDateUtc,CreatedByUserId,IsDeleted,SourceEventId,EntryTypeCode)
VALUES(@Reversal,@TenantId,CONCAT(N'JE-REV-',REPLACE(CONVERT(nvarchar(36),@Reversal),N'-',N'')),@ReversalDate,@Reason,@Credit,@Debit,N'Posted',SYSUTCDATETIME(),@ActorUserId,0,@id,N'ManualReversal');
INSERT Finance.JournalEntryLine(JournalEntryLineId,JournalEntryId,[LineNo],ChartOfAccountId,DebitAmount,CreditAmount,AccountId,EngagementId,Memo,TenantId,PolicyId,AccountingCategoryCode)
SELECT NEWID(),@Reversal,[LineNo],ChartOfAccountId,CreditAmount,DebitAmount,AccountId,EngagementId,@Reason,TenantId,PolicyId,AccountingCategoryCode FROM Finance.JournalEntryLine WHERE JournalEntryId=@id AND TenantId=@TenantId;
COMMIT; SELECT @Reversal;
""";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleAsync<Guid>(new CommandDefinition(sql, new { id, request.TenantId, request.ReversalDate, request.Reason, request.ActorUserId }, cancellationToken: cancellationToken));
    }

    private static void ValidateTotals(CreateJournalEntryRequest request)
    {
        if (request.TenantId == Guid.Empty || request.TotalDebit<0 || request.TotalCredit<0 || request.TotalDebit!=request.TotalCredit
            || decimal.Round(request.TotalDebit,2)!=request.TotalDebit || decimal.Round(request.TotalCredit,2)!=request.TotalCredit)
            throw new InvalidOperationException("A tenant and balanced, nonnegative journal totals with at most two decimal places are required.");
    }
}