using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class InvoiceRepository : IInvoiceRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;

    public InvoiceRepository(ISqlConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task TransitionAsync(Guid id, Guid tenantId, bool voidInvoice, Guid? actorUserId, CancellationToken cancellationToken = default)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty) throw new ArgumentException("Invoice and tenant are required.");
        const string sql = """
SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN;
DECLARE @Current nvarchar(50),@Target int,@Total decimal(18,2),@Balance decimal(18,2),@Source uniqueidentifier,@Policy uniqueidentifier,@Subtotal decimal(18,2),@Tax decimal(18,2);
SELECT @Current=s.StatusCode,@Total=i.TotalAmount,@Balance=i.BalanceAmount,@Source=i.SourceEventId,@Policy=i.PolicyId,@Subtotal=i.SubtotalAmount,@Tax=i.TaxAmount
FROM Billing.Invoice i WITH(UPDLOCK,HOLDLOCK) JOIN Master.StatusCode s ON s.StatusCodeId=i.InvoiceStatusCodeId
JOIN Master.StatusCategory c ON c.StatusCategoryId=s.StatusCategoryId AND c.CategoryCode=N'INVOICE'
WHERE i.InvoiceId=@id AND i.TenantId=@tenantId AND i.IsDeleted=0;
IF @Current IS NULL THROW 52661,N'Invoice not found or legacy status mapping requires authoritative repair.',1;
SELECT @Target=s.StatusCodeId FROM Master.StatusCode s JOIN Master.StatusCategory c ON c.StatusCategoryId=s.StatusCategoryId
WHERE c.CategoryCode=N'INVOICE' AND s.StatusCode=CASE WHEN @voidInvoice=1 THEN N'VOID' ELSE N'FINALIZED' END AND s.IsActive=1;
IF @Target IS NULL THROW 52662,N'Target invoice status is not configured.',1;
IF (@voidInvoice=1 AND @Current=N'VOID') OR (@voidInvoice=0 AND @Current=N'FINALIZED') BEGIN COMMIT; RETURN; END;
IF @voidInvoice=0 AND @Current<>N'DRAFT' THROW 52663,N'Only a persisted draft can be issued.',1;
IF @Current NOT IN(N'DRAFT',N'FINALIZED',N'SENT',N'OVERDUE') THROW 52664,N'This invoice status cannot be voided.',1;
IF @Source IS NOT NULL OR @Policy IS NOT NULL THROW 52665,N'Source-owned invoices require the originating workflow to coordinate subledger and GL changes.',1;
IF @Total<=0 OR @Balance<>@Total OR EXISTS(SELECT 1 FROM Billing.PaymentApplication WITH(UPDLOCK,HOLDLOCK) WHERE InvoiceId=@id)
    OR EXISTS(SELECT 1 FROM Billing.AgencyBillPaymentAllocation a WITH(UPDLOCK,HOLDLOCK)
        JOIN Billing.AgencyBillReceivable r WITH(UPDLOCK,HOLDLOCK) ON r.AgencyBillReceivableId=a.AgencyBillReceivableId
        WHERE r.SourceInvoiceId=@id)
    THROW 52666,N'Invoice must have a positive unapplied balance and no payment history.',1;
IF @voidInvoice=0 AND (@Subtotal<>(SELECT COALESCE(SUM(LineAmount),0) FROM Billing.InvoiceLine WHERE InvoiceId=@id AND IsDeleted=0)
    OR @Tax<>(SELECT COALESCE(SUM(TaxAmount),0) FROM Billing.InvoiceLine WHERE InvoiceId=@id AND IsDeleted=0)
    OR @Total<>@Subtotal+@Tax OR EXISTS(SELECT 1 FROM Billing.InvoiceLine WHERE InvoiceId=@id AND IsDeleted=0 AND (TenantId IS NULL OR TenantId<>@tenantId OR LineAmount<0 OR TaxAmount<0)))
    THROW 52667,N'Invoice lines, tenant, tax and totals must agree before issuance.',1;
UPDATE Billing.Invoice SET InvoiceStatusCodeId=@Target,StatusCode=CASE WHEN @voidInvoice=1 THEN N'Void' ELSE N'Finalized' END,
    BalanceAmount=CASE WHEN @voidInvoice=1 THEN 0 ELSE BalanceAmount END,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@actorUserId
WHERE InvoiceId=@id AND TenantId=@tenantId AND IsDeleted=0;
COMMIT;
""";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { id, tenantId, voidInvoice, actorUserId }, cancellationToken: cancellationToken));
    }

    public async Task<InvoiceDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        const string sql = @"SELECT InvoiceId, TenantId, InvoiceNumber, AccountId, AgreementId, TotalAmount, BalanceAmount, InvoiceStatusCodeId AS StatusCode, (SELECT StatusName FROM Master.StatusCode WHERE StatusCodeId=InvoiceStatusCodeId) StatusName, (SELECT StatusCode FROM Master.StatusCode WHERE StatusCodeId=InvoiceStatusCodeId) StatusValue, DueDate, CreatedDateUtc FROM Billing.Invoice WHERE InvoiceId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleOrDefaultAsync<InvoiceDto>(
            new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<PagedResult<InvoiceDto>> SearchAsync(Guid tenantId, string? searchTerm, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        var sql = RepositorySql.BuildPagedSearchSql(
            "Billing.Invoice",
            "InvoiceId, TenantId, InvoiceNumber, AccountId, AgreementId, TotalAmount, BalanceAmount, InvoiceStatusCodeId AS StatusCode, (SELECT StatusName FROM Master.StatusCode WHERE StatusCodeId=InvoiceStatusCodeId) StatusName, (SELECT StatusCode FROM Master.StatusCode WHERE StatusCodeId=InvoiceStatusCodeId) StatusValue, DueDate, CreatedDateUtc",
            "InvoiceNumber LIKE '%' + @SearchTerm + '%'",
            "CreatedDateUtc DESC",
            true);

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(
            new CommandDefinition(sql, new
            {
                TenantId = tenantId,
                SearchTerm = searchTerm,
                Offset = (Math.Max(pageNumber, 1) - 1) * Math.Max(pageSize, 1),
                PageSize = Math.Max(pageSize, 1)
            }, cancellationToken: cancellationToken));

        var items = (await multi.ReadAsync<InvoiceDto>()).AsList();
        var total = await multi.ReadSingleAsync<int>();

        return new PagedResult<InvoiceDto>
        {
            Items = items,
            TotalCount = total,
            PageNumber = pageNumber,
            PageSize = pageSize
        };
    }
}
