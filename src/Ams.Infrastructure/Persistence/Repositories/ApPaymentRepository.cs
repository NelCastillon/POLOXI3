using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Finance;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class ApPaymentRepository : IApPaymentRepository
{
    private readonly ISqlConnectionFactory _connectionFactory;

    public ApPaymentRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    public async Task<ApPaymentDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SELECT
    ApPaymentId,
    TenantId,
    VendorId,
    ApInvoiceId,
    PaymentDate,
    Amount,
    PaymentMethodCode,
    ReferenceNumber,
    Notes,
    StatusCode,
    CreatedDateUtc
FROM Finance.ApPayment
WHERE ApPaymentId = @Id AND COALESCE(IsDeleted, 0) = 0";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleOrDefaultAsync<ApPaymentDto>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<PagedResult<ApPaymentDto>> SearchAsync(Guid tenantId, string? searchTerm, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        var selectColumns = "ApPaymentId, TenantId, VendorId, ApInvoiceId, PaymentDate, Amount, PaymentMethodCode, ReferenceNumber, Notes, StatusCode, CreatedDateUtc";
        var searchPredicate = "ReferenceNumber LIKE '%' + @SearchTerm + '%' OR Notes LIKE '%' + @SearchTerm + '%' OR PaymentMethodCode LIKE '%' + @SearchTerm + '%' OR StatusCode LIKE '%' + @SearchTerm + '%'";
        var sql = RepositorySql.BuildPagedSearchSql("Finance.ApPayment", selectColumns, searchPredicate, "PaymentDate DESC");

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql, new { TenantId = tenantId, SearchTerm = searchTerm, Offset = (Math.Max(pageNumber, 1) - 1) * pageSize, PageSize = pageSize }, cancellationToken: cancellationToken));
        var items = (await multi.ReadAsync<ApPaymentDto>()).AsList();
        var total = await multi.ReadSingleAsync<int>();
        return new PagedResult<ApPaymentDto> { Items = items, TotalCount = total, PageNumber = pageNumber, PageSize = pageSize };
    }

    public async Task<Guid> CreateAsync(CreateApPaymentRequest request, CancellationToken cancellationToken = default)
    {
        ValidatePayment(request);
        if (request.StatusCode == "Void") throw new InvalidOperationException("A new payment cannot be void.");
        var id = Guid.NewGuid();
        const string sql = TransactionStart + @"
INSERT INTO Finance.ApPayment (ApPaymentId, TenantId, VendorId, ApInvoiceId, PaymentDate, Amount, PaymentMethodCode, ReferenceNumber, Notes, StatusCode, CreatedDateUtc, CreatedByUserId, ModifiedDateUtc, ModifiedByUserId, IsDeleted)
VALUES (@Id, @TenantId, @VendorId, @ApInvoiceId, @PaymentDate, @Amount, @PaymentMethodCode, @ReferenceNumber, @Notes, @StatusCode, SYSUTCDATETIME(), @CreatedByUserId, NULL, NULL, 0);
SET @Delta=CASE WHEN @StatusCode=N'Processed' THEN @Amount ELSE 0 END;
" + ApplyInvoiceDelta + "COMMIT;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.VendorId, request.ApInvoiceId, request.PaymentDate, request.Amount, request.PaymentMethodCode, request.ReferenceNumber, request.Notes, request.StatusCode, request.CreatedByUserId }, cancellationToken: cancellationToken));
        return id;
    }

    public async Task UpdateAsync(Guid id, UpdateApPaymentRequest request, CancellationToken cancellationToken = default)
    {
        ValidatePayment(request);
        if (id == Guid.Empty || id != request.ApPaymentId) throw new InvalidOperationException("Route and AP payment IDs must match.");
        const string sql = TransactionStart + @"
DECLARE @OldStatus nvarchar(50), @OldAmount decimal(18,2), @OldInvoice uniqueidentifier, @OldVendor uniqueidentifier, @OldDate date, @OldMethod nvarchar(50), @OldReference nvarchar(100);
SELECT @OldStatus=StatusCode,@OldAmount=Amount,@OldInvoice=ApInvoiceId,@OldVendor=VendorId,@OldDate=PaymentDate,@OldMethod=PaymentMethodCode,@OldReference=ReferenceNumber
FROM Finance.ApPayment WITH(UPDLOCK,HOLDLOCK) WHERE ApPaymentId=@Id AND TenantId=@TenantId AND IsDeleted=0;
IF @OldStatus IS NULL THROW 52600,N'AP payment was not found in this tenant.',1;
IF @OldStatus=N'Void' AND @StatusCode<>N'Void' THROW 52601,N'A void payment cannot be reopened.',1;
IF @OldStatus=N'Processed' AND @StatusCode=N'Pending' THROW 52602,N'Void the processed payment rather than resetting it to pending.',1;
IF @OldStatus IN(N'Processed',N'Void') AND (@OldAmount<>@Amount OR ISNULL(@OldInvoice,'00000000-0000-0000-0000-000000000000')<>ISNULL(@ApInvoiceId,'00000000-0000-0000-0000-000000000000') OR @OldVendor<>@VendorId OR @OldDate<>@PaymentDate OR @OldMethod<>@PaymentMethodCode OR ISNULL(@OldReference,N'')<>ISNULL(@ReferenceNumber,N''))
    THROW 52603,N'Processed or void payment financial details cannot be edited.',1;
SET @Delta=CASE WHEN @StatusCode=N'Processed' THEN @Amount ELSE 0 END-CASE WHEN @OldStatus=N'Processed' THEN @OldAmount ELSE 0 END;
UPDATE Finance.ApPayment
SET VendorId = @VendorId,
    ApInvoiceId = @ApInvoiceId,
    PaymentDate = @PaymentDate,
    Amount = @Amount,
    PaymentMethodCode = @PaymentMethodCode,
    ReferenceNumber = @ReferenceNumber,
    Notes = @Notes,
    StatusCode = @StatusCode,
    ModifiedDateUtc = SYSUTCDATETIME(),
    ModifiedByUserId = @ModifiedByUserId
WHERE ApPaymentId = @Id AND TenantId=@TenantId AND IsDeleted=0;
" + ApplyInvoiceDelta + "COMMIT;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.VendorId, request.ApInvoiceId, request.PaymentDate, request.Amount, request.PaymentMethodCode, request.ReferenceNumber, request.Notes, request.StatusCode, request.ModifiedByUserId }, cancellationToken: cancellationToken));
    }

    private const string TransactionStart = @"
SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN;
DECLARE @Delta decimal(18,2)=0;
IF NOT EXISTS(SELECT 1 FROM Finance.Vendor WITH(UPDLOCK,HOLDLOCK) WHERE VendorId=@VendorId AND TenantId=@TenantId AND IsDeleted=0)
    THROW 52604,N'An existing vendor in this tenant is required.',1;
IF @ApInvoiceId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Finance.ApInvoice WITH(UPDLOCK,HOLDLOCK) WHERE ApInvoiceId=@ApInvoiceId AND TenantId=@TenantId AND VendorId=@VendorId AND IsDeleted=0)
    THROW 52605,N'AP invoice must belong to this tenant and vendor.',1;
";

    private const string ApplyInvoiceDelta = @"
IF @ApInvoiceId IS NOT NULL AND @Delta<>0
BEGIN
    IF EXISTS(SELECT 1 FROM Finance.ApInvoice WHERE ApInvoiceId=@ApInvoiceId AND TenantId=@TenantId AND (StatusCode=N'Void' OR AmountPaid+@Delta<0 OR AmountPaid+@Delta>Amount))
        THROW 52606,N'Payment application exceeds the invoice balance or targets a void invoice; reconcile existing applications first.',1;
    UPDATE Finance.ApInvoice SET AmountPaid=AmountPaid+@Delta,
        StatusCode=CASE WHEN AmountPaid+@Delta=Amount THEN N'Paid' WHEN StatusCode=N'Paid' THEN N'Open' ELSE StatusCode END,
        ModifiedDateUtc=SYSUTCDATETIME()
    WHERE ApInvoiceId=@ApInvoiceId AND TenantId=@TenantId AND IsDeleted=0;
END;
";

    private static void ValidatePayment(CreateApPaymentRequest request)
    {
        if (request.TenantId == Guid.Empty || request.VendorId == Guid.Empty || request.ApInvoiceId == Guid.Empty
            || request.Amount <= 0 || request.Amount > 100000000 || decimal.Round(request.Amount, 2) != request.Amount
            || request.StatusCode is not ("Pending" or "Processed" or "Void") || string.IsNullOrWhiteSpace(request.PaymentMethodCode))
            throw new InvalidOperationException("A tenant, vendor, positive two-decimal payment amount and supported payment state are required.");
    }

}