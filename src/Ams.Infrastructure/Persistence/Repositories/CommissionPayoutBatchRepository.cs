using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Commissions;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class CommissionPayoutBatchRepository : ICommissionPayoutBatchRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;

    public CommissionPayoutBatchRepository(ISqlConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<CommissionPayoutBatchDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        const string sql = SelectSql + " WHERE PayoutBatchId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleOrDefaultAsync<CommissionPayoutBatchDto>(
            new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<PagedResult<CommissionPayoutBatchDto>> SearchAsync(Guid tenantId, string? searchTerm, string? statusCode = null, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        const string sql = SelectSql + @"
WHERE TenantId = @TenantId
  AND IsDeleted = 0
  AND (@SearchTerm IS NULL OR @SearchTerm = N'' OR BatchReference LIKE N'%' + @SearchTerm + N'%' OR StatusCode LIKE N'%' + @SearchTerm + N'%')
  AND (@StatusCode IS NULL OR @StatusCode = N'' OR StatusCode = @StatusCode)
ORDER BY PayPeriodEnd DESC, CreatedDateUtc DESC, PayoutBatchId
OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;

SELECT COUNT(1)
FROM Commission.CommissionPayoutBatch
WHERE TenantId = @TenantId
  AND IsDeleted = 0
  AND (@SearchTerm IS NULL OR @SearchTerm = N'' OR BatchReference LIKE N'%' + @SearchTerm + N'%' OR StatusCode LIKE N'%' + @SearchTerm + N'%')
  AND (@StatusCode IS NULL OR @StatusCode = N'' OR StatusCode = @StatusCode);";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(
            new CommandDefinition(sql, new
            {
                TenantId = tenantId,
                SearchTerm = searchTerm,
                StatusCode = statusCode,
                Offset = (Math.Max(pageNumber, 1) - 1) * Math.Max(pageSize, 1),
                PageSize = Math.Max(pageSize, 1)
            }, cancellationToken: cancellationToken));

        var items = (await multi.ReadAsync<CommissionPayoutBatchDto>()).AsList();
        var total = await multi.ReadSingleAsync<int>();

        return new PagedResult<CommissionPayoutBatchDto>
        {
            Items = items,
            TotalCount = total,
            PageNumber = pageNumber,
            PageSize = pageSize
        };
    }

    public async Task<Guid> CreateAsync(CreateCommissionPayoutBatchRequest request, CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid();
        const string sql = DraftSql + @"
INSERT Commission.CommissionPayoutBatch(CommissionPayoutBatchId,PayoutBatchId,TenantId,BatchNumber,BatchReference,PeriodStartDate,PeriodEndDate,PayPeriodStart,PayPeriodEnd,TotalPayoutAmount,TotalAmount,PayoutCount,StatusCodeId,StatusCode,CurrencyCode,CreatedDateUtc,CreatedByUserId,IsDeleted)
SELECT @Id,@Id,@TenantId,@BatchReference,@BatchReference,@PayPeriodStart,@PayPeriodEnd,@PayPeriodStart,@PayPeriodEnd,@TotalAmount,@TotalAmount,@PayoutCount,@DraftId,@StatusCode,c.CurrencyCode,SYSUTCDATETIME(),@CreatedByUserId,0
FROM Core.Tenant t JOIN Master.Currency c ON c.CurrencyCode=COALESCE(NULLIF(t.DefaultCurrencyCode,''),t.CurrencyCode) AND c.IsActive=1
WHERE t.TenantId=@TenantId;
IF @@ROWCOUNT<>1 THROW 52746,'Configure an active tenant currency before creating a payout batch.',1;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.BatchReference, request.PayPeriodStart, request.PayPeriodEnd, request.TotalAmount, request.PayoutCount, request.StatusCode, request.ProcessedByUserId, request.ProcessedDateUtc, request.CreatedByUserId }, cancellationToken: cancellationToken));
        return id;
    }

    public async Task UpdateAsync(Guid id, UpdateCommissionPayoutBatchRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = DraftSql + @"
UPDATE b SET BatchNumber=@BatchReference,BatchReference=@BatchReference,PeriodStartDate=@PayPeriodStart,PeriodEndDate=@PayPeriodEnd,
    PayPeriodStart=@PayPeriodStart,PayPeriodEnd=@PayPeriodEnd,TotalAmount=@TotalAmount,TotalPayoutAmount=@TotalAmount,PayoutCount=@PayoutCount,
    ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@ModifiedByUserId
FROM Commission.CommissionPayoutBatch b WHERE b.PayoutBatchId=@Id AND b.TenantId=@TenantId AND b.IsDeleted=0 AND b.StatusCodeId=@DraftId
    AND b.StatusCode=@StatusCode AND b.ProcessedDateUtc IS NULL AND b.ApprovedDateUtc IS NULL AND b.ReleasedDateUtc IS NULL
    AND b.TotalAmount=b.TotalPayoutAmount
    AND NOT EXISTS(SELECT 1 FROM Commission.CommissionPayoutItem i WITH(HOLDLOCK) WHERE i.CommissionPayoutBatchId=b.CommissionPayoutBatchId)
    AND NOT EXISTS(SELECT 1 FROM Commission.CommissionPayoutStatement s WITH(HOLDLOCK) WHERE s.PayoutBatchId=b.PayoutBatchId AND s.TenantId=b.TenantId AND s.IsDeleted=0);
IF @@ROWCOUNT<>1 THROW 52747,'Only unassigned tenant draft batches can be edited.',1;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.BatchReference, request.PayPeriodStart, request.PayPeriodEnd, request.TotalAmount, request.PayoutCount, request.StatusCode, request.ProcessedByUserId, request.ProcessedDateUtc, request.ModifiedByUserId }, cancellationToken: cancellationToken));
    }

    public Task EnsureSeedAsync(Guid tenantId, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    private const string DraftSql = @"
DECLARE @DraftId int;
SELECT @DraftId=s.StatusCodeId FROM Master.StatusCode s JOIN Master.StatusCategory c ON c.StatusCategoryId=s.StatusCategoryId
WHERE c.CategoryCode=N'COMMISSION_PAYOUT' AND s.StatusCode=N'DRAFT' AND s.IsActive=1 AND s.StatusCode=UPPER(@StatusCode);
IF @@ROWCOUNT<>1 OR @ProcessedDateUtc IS NOT NULL OR @ProcessedByUserId IS NOT NULL OR @PayPeriodStart>@PayPeriodEnd
    THROW 52745,'Only configured drafts with valid dates can be saved. Use verified payouts for settlement.',1;
";

    private const string SelectSql = @"
SELECT PayoutBatchId,
       TenantId,
       COALESCE(NULLIF(BatchReference, N''), CASE WHEN COL_LENGTH(N'Commission.CommissionPayoutBatch', N'BatchNumber') IS NOT NULL THEN BatchNumber ELSE CONVERT(nvarchar(36), PayoutBatchId) END) AS BatchReference,
       PayPeriodStart,
       PayPeriodEnd,
       TotalAmount,
       TotalPayoutAmount,
       PayoutCount,
       StatusCode,
       ProcessedByUserId,
       ProcessedDateUtc,
       CreatedDateUtc
FROM Commission.CommissionPayoutBatch";
}
