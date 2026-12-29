using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Finance;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class ApInvoiceRepository : IApInvoiceRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;

    public ApInvoiceRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    public async Task<ApInvoiceDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SELECT
    ApInvoiceId,
    TenantId,
    VendorId,
    InvoiceNumber,
    InvoiceDate,
    DueDate,
    Amount,
    AmountPaid,
    TaxAmount,
    StatusCode,
    GLAccountId,
    AgreementId,
    Description,
    Notes,
    CreatedDateUtc
FROM Finance.ApInvoice
WHERE ApInvoiceId = @Id AND COALESCE(IsDeleted, 0) = 0";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleOrDefaultAsync<ApInvoiceDto>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<PagedResult<ApInvoiceDto>> SearchAsync(Guid tenantId, string? searchTerm, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        var selectColumns = "ApInvoiceId, TenantId, VendorId, InvoiceNumber, InvoiceDate, DueDate, Amount, AmountPaid, TaxAmount, StatusCode, GLAccountId, AgreementId, Description, Notes, CreatedDateUtc";
        var searchPredicate = "InvoiceNumber LIKE '%' + @SearchTerm + '%' OR Description LIKE '%' + @SearchTerm + '%' OR Notes LIKE '%' + @SearchTerm + '%' OR StatusCode LIKE '%' + @SearchTerm + '%'";

        var sql = RepositorySql.BuildPagedSearchSql("Finance.ApInvoice", selectColumns, searchPredicate, "InvoiceDate DESC");

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql, new { TenantId = tenantId, SearchTerm = searchTerm, Offset = (Math.Max(pageNumber, 1) - 1) * pageSize, PageSize = pageSize }, cancellationToken: cancellationToken));
        var items = (await multi.ReadAsync<ApInvoiceDto>()).AsList();
        var total = await multi.ReadSingleAsync<int>();
        return new PagedResult<ApInvoiceDto> { Items = items, TotalCount = total, PageNumber = pageNumber, PageSize = pageSize };
    }

    public async Task<Guid> CreateAsync(CreateApInvoiceRequest request, CancellationToken cancellationToken = default)
    {
        ValidateInvoice(request);
        if (request.AmountPaid != 0 || request.StatusCode is "Paid" or "Void")
            throw new InvalidOperationException("Create an unpaid invoice; record payment applications separately.");
        var id = Guid.NewGuid();
        const string sql = @"
SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN;
IF NOT EXISTS(SELECT 1 FROM Finance.Vendor WITH(UPDLOCK,HOLDLOCK) WHERE VendorId=@VendorId AND TenantId=@TenantId AND IsDeleted=0)
    THROW 52610,N'An existing vendor in this tenant is required.',1;
INSERT INTO Finance.ApInvoice (ApInvoiceId, TenantId, VendorId, InvoiceNumber, InvoiceDate, DueDate, Amount, AmountPaid, TaxAmount, StatusCode, GLAccountId, AgreementId, Description, Notes, CreatedDateUtc, CreatedByUserId, ModifiedDateUtc, ModifiedByUserId, IsDeleted)
VALUES (@Id, @TenantId, @VendorId, @InvoiceNumber, @InvoiceDate, @DueDate, @Amount, 0, @TaxAmount, @StatusCode, @GLAccountId, @AgreementId, @Description, @Notes, SYSUTCDATETIME(), @CreatedByUserId, NULL, NULL, 0);
COMMIT;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.VendorId, request.InvoiceNumber, request.InvoiceDate, request.DueDate, request.Amount, request.AmountPaid, request.TaxAmount, request.StatusCode, request.GLAccountId, request.AgreementId, request.Description, request.Notes, request.CreatedByUserId }, cancellationToken: cancellationToken));
        return id;
    }

    public async Task UpdateAsync(Guid id, UpdateApInvoiceRequest request, CancellationToken cancellationToken = default)
    {
        ValidateInvoice(request);
        if (id == Guid.Empty || id != request.ApInvoiceId) throw new InvalidOperationException("Route and AP invoice IDs must match.");
        const string sql = @"
SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN;
DECLARE @Paid decimal(18,2),@Vendor uniqueidentifier,@Status nvarchar(50);
SELECT @Paid=AmountPaid,@Vendor=VendorId,@Status=StatusCode FROM Finance.ApInvoice WITH(UPDLOCK,HOLDLOCK)
WHERE ApInvoiceId=@Id AND TenantId=@TenantId AND IsDeleted=0;
IF @Status IS NULL THROW 52611,N'AP invoice was not found in this tenant.',1;
IF NOT EXISTS(SELECT 1 FROM Finance.Vendor WITH(UPDLOCK,HOLDLOCK) WHERE VendorId=@VendorId AND TenantId=@TenantId AND IsDeleted=0)
    THROW 52610,N'An existing vendor in this tenant is required.',1;
IF @Status=N'Void' THROW 52612,N'A void AP invoice cannot be edited or reopened.',1;
IF @Amount<@Paid THROW 52613,N'Invoice amount cannot be less than its recorded payments.',1;
IF @StatusCode=N'Paid' AND @Paid<>@Amount THROW 52614,N'Record AP payment applications before marking an invoice paid.',1;
IF @StatusCode=N'Void' AND (@Paid<>0 OR EXISTS(SELECT 1 FROM Finance.ApPayment WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND ApInvoiceId=@Id AND IsDeleted=0 AND StatusCode<>N'Void'))
    THROW 52615,N'Void linked payments and reconcile the invoice balance before voiding the invoice.',1;
IF @Vendor<>@VendorId AND (@Paid<>0 OR EXISTS(SELECT 1 FROM Finance.ApPayment WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND ApInvoiceId=@Id AND IsDeleted=0))
    THROW 52616,N'An invoice with payment history cannot change vendor.',1;
UPDATE Finance.ApInvoice
SET VendorId = @VendorId,
    InvoiceNumber = @InvoiceNumber,
    InvoiceDate = @InvoiceDate,
    DueDate = @DueDate,
    Amount = @Amount,
    TaxAmount = @TaxAmount,
    StatusCode = CASE WHEN @StatusCode=N'Void' THEN N'Void' WHEN @Paid=@Amount THEN N'Paid' WHEN @StatusCode=N'Paid' THEN N'Open' ELSE @StatusCode END,
    GLAccountId = @GLAccountId,
    AgreementId = @AgreementId,
    Description = @Description,
    Notes = @Notes,
    ModifiedDateUtc = SYSUTCDATETIME(),
    ModifiedByUserId = @ModifiedByUserId
WHERE ApInvoiceId = @Id AND TenantId=@TenantId AND IsDeleted=0;
COMMIT;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.VendorId, request.InvoiceNumber, request.InvoiceDate, request.DueDate, request.Amount, request.TaxAmount, request.StatusCode, request.GLAccountId, request.AgreementId, request.Description, request.Notes, request.ModifiedByUserId }, cancellationToken: cancellationToken));
    }

    private static void ValidateInvoice(CreateApInvoiceRequest request)
    {
        if (request.TenantId == Guid.Empty || request.VendorId == Guid.Empty || request.Amount <= 0 || request.Amount > 100000000
            || decimal.Round(request.Amount, 2) != request.Amount || request.TaxAmount < 0 || request.DueDate < request.InvoiceDate
            || string.IsNullOrWhiteSpace(request.InvoiceNumber) || request.StatusCode is not ("Open" or "Pending" or "Paid" or "Void"))
            throw new InvalidOperationException("An AP invoice requires a tenant, vendor, positive two-decimal amount, valid dates and supported state.");
    }
}