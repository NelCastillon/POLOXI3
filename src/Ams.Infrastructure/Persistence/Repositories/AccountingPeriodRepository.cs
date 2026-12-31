using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Finance;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class AccountingPeriodRepository : IAccountingPeriodRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;

    public AccountingPeriodRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    public async Task<AccountingPeriodDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {

        const string sql = @"
SELECT AccountingPeriodId, TenantId, PeriodCode, PeriodName, StartDate, EndDate, StatusCode, CreatedDateUtc
FROM Finance.AccountingPeriod
WHERE AccountingPeriodId = @Id AND COALESCE(IsDeleted, 0) = 0";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleOrDefaultAsync<AccountingPeriodDto>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<PagedResult<AccountingPeriodDto>> SearchAsync(Guid tenantId, string? searchTerm, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {

        var selectColumns = "AccountingPeriodId, TenantId, PeriodCode, PeriodName, StartDate, EndDate, StatusCode, CreatedDateUtc";
        var searchPredicate = "PeriodName LIKE '%' + @SearchTerm + '%' OR PeriodCode LIKE '%' + @SearchTerm + '%' OR StatusCode LIKE '%' + @SearchTerm + '%'";
        var sql = RepositorySql.BuildPagedSearchSql("Finance.AccountingPeriod", selectColumns, searchPredicate, "StartDate DESC, AccountingPeriodId");

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql, new { TenantId = tenantId, SearchTerm = searchTerm, Offset = (Math.Max(pageNumber, 1) - 1) * pageSize, PageSize = pageSize }, cancellationToken: cancellationToken));
        var items = (await multi.ReadAsync<AccountingPeriodDto>()).AsList();
        var total = await multi.ReadSingleAsync<int>();
        return new PagedResult<AccountingPeriodDto> { Items = items, TotalCount = total, PageNumber = pageNumber, PageSize = pageSize };
    }

    public async Task<Guid> OpenNextMonthAsync(Guid tenantId, Guid actorId, DateOnly expectedStart, CancellationToken cancellationToken)
    {
        const string sql = """
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            DECLARE @now datetime2=SYSUTCDATETIME(), @id uniqueidentifier, @start date, @end date;
            SET @start=DATEADD(day,1,EOMONTH(@now));
            SET @end=EOMONTH(@start);
            IF @ExpectedStart<>@start OR NOT EXISTS(SELECT 1 FROM IAM.[User] WITH(HOLDLOCK) WHERE TenantId=@TenantId AND UserId=@ActorId AND IsActive=1 AND IsDeleted=0)
                THROW 52750,'Refresh the month and verify your tenant membership.',1;
            IF (SELECT COUNT(*) FROM Finance.AccountingPeriod WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND IsDeleted=0
                AND StartDate=DATEADD(month,-1,@start) AND EndDate=EOMONTH(@now) AND StatusCode IN(N'Open',N'Closed',N'Locked'))<>1
                THROW 52751,'A single current monthly period is required.',1;
            SELECT @id=AccountingPeriodId FROM Finance.AccountingPeriod WITH(UPDLOCK,HOLDLOCK)
            WHERE TenantId=@TenantId AND IsDeleted=0 AND StartDate=@start AND EndDate=@end AND StatusCode=N'Open';
            IF @id IS NULL
            BEGIN
                IF EXISTS(SELECT 1 FROM Finance.AccountingPeriod WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND IsDeleted=0
                    AND ((StartDate<=@end AND EndDate>=@start) OR PeriodCode=CONVERT(char(7),@start,126)))
                    THROW 52752,'The next month already has a conflicting or closed period.',1;
                SET @id=NEWID();
                INSERT Finance.AccountingPeriod(AccountingPeriodId,TenantId,PeriodCode,PeriodName,StartDate,EndDate,StatusCode,CreatedDateUtc,CreatedByUserId,IsDeleted)
                VALUES(@id,@TenantId,CONVERT(char(7),@start,126),FORMAT(@start,'MMMM yyyy','en-US'),@start,@end,N'Open',@now,@ActorId,0);
                INSERT Audit.AuditLog(AuditLogId,TenantId,EntityName,EntityId,EventTypeCode,ActionName,PerformedByUserId,PerformedDateUtc,SourceName,IsSystemGenerated,CreatedDateUtc,CreatedByUserId,IsDeleted,NewValues)
                VALUES(NEWID(),@TenantId,N'Finance.AccountingPeriod',@id,N'Create',N'Open next month',@ActorId,@now,N'Finance',0,@now,@ActorId,0,
                    (SELECT @start StartDate,@end EndDate,N'Open' StatusCode FOR JSON PATH,WITHOUT_ARRAY_WRAPPER));
            END;
            COMMIT;
            SELECT @id;
            """;
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleAsync<Guid>(new CommandDefinition(sql, new { tenantId, actorId, expectedStart }, cancellationToken: cancellationToken));
    }

    public async Task<Guid> CreateAsync(CreateAccountingPeriodRequest request, CancellationToken cancellationToken = default)
    {

        var id = Guid.NewGuid();
        const string sql = @"
INSERT INTO Finance.AccountingPeriod (AccountingPeriodId, TenantId, PeriodCode, PeriodName, StartDate, EndDate, StatusCode, CreatedDateUtc, CreatedByUserId, ModifiedDateUtc, ModifiedByUserId, IsDeleted)
VALUES (@Id, @TenantId, @PeriodCode, @PeriodName, @StartDate, @EndDate, @StatusCode, SYSUTCDATETIME(), @CreatedByUserId, NULL, NULL, 0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.PeriodCode, request.PeriodName, request.StartDate, request.EndDate, request.StatusCode, request.CreatedByUserId }, cancellationToken: cancellationToken));
        return id;
    }

    public async Task UpdateAsync(Guid id, UpdateAccountingPeriodRequest request, CancellationToken cancellationToken = default)
    {

        const string sql = @"
UPDATE Finance.AccountingPeriod
SET PeriodCode = @PeriodCode,
    PeriodName = @PeriodName,
    StartDate = @StartDate,
    EndDate = @EndDate,
    StatusCode = @StatusCode,
    ModifiedDateUtc = SYSUTCDATETIME(),
    ModifiedByUserId = @ModifiedByUserId
WHERE AccountingPeriodId = @Id AND TenantId = @TenantId AND COALESCE(IsDeleted, 0) = 0;
IF @@ROWCOUNT<>1 THROW 52715,'Period not found in this tenant.',1;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.PeriodCode, request.PeriodName, request.StartDate, request.EndDate, request.StatusCode, request.ModifiedByUserId }, cancellationToken: cancellationToken));
    }
}