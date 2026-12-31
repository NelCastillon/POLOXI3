using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Finance;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class TrialBalanceSnapshotRepository(ISqlConnectionFactory connectionFactory) : ITrialBalanceSnapshotRepository
{
    private const string Columns = "TrialBalanceSnapshotId, TenantId, SnapshotDate, AccountingPeriodId, GLAccountId, AccountCode, AccountName, DebitBalance, CreditBalance, NetBalance, CreatedDateUtc";

    public async Task<int> CaptureAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        try
        {
            return await cn.QuerySingleAsync<int>(new CommandDefinition("Finance.CaptureTrialBalance",
                new { TenantId = tenantId, UserId = userId }, commandType: System.Data.CommandType.StoredProcedure, cancellationToken: cancellationToken));
        }
        catch (SqlException ex) when (ex.Number is >= 52708 and <= 52713)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
    }

    public async Task<IReadOnlyList<FinancialSourceDto>> SourcesAsync(Guid tenantId, bool includeCommissions, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT f.TenantId,f.SourceId,f.PolicyId,f.PolicyNumber,f.SourceKind,f.SourceStatus,f.Amount,f.RelatedAmount,f.CurrencyCode,
                   f.JournalEntryId,f.EntryNumber,f.ControlStatus,f.Review,f.IsCommission,link.PaymentId,link.PolicyBindTransactionId,
                   (SELECT COUNT(*) FROM DMS.Document d WHERE d.TenantId=f.TenantId AND d.IsDeleted=0 AND d.FileSizeBytes>0
                       AND NULLIF(TRIM(d.StoragePath),N'') IS NOT NULL AND d.EntityId=f.SourceId
                       AND PARSENAME(d.EntityName,1)=CASE f.SourceKind
                           WHEN N'Binding' THEN N'PolicyBindTransaction' WHEN N'Journal' THEN N'JournalEntry'
                           WHEN N'Invoice' THEN N'Invoice' WHEN N'Payment' THEN N'Payment'
                           WHEN N'Invoice payment application' THEN N'PaymentApplication'
                           WHEN N'PaymentAllocation' THEN N'AgencyBillPaymentAllocation' WHEN N'PaymentAllocationReversal' THEN N'AgencyBillPaymentAllocation'
                           WHEN N'Payment allocation' THEN N'AgencyBillPaymentAllocation' WHEN N'Carrier payable' THEN N'CarrierPayable'
                           WHEN N'Commission payout' THEN N'CommissionPayout' WHEN N'Commission accrual' THEN N'CommissionAccrualEntry'
                           WHEN N'Commission transaction' THEN N'CommissionTransaction' WHEN N'Commission receivable' THEN N'CommissionExpectedReceivable'
                           ELSE N'PolicyTransaction' END) AS LinkedDocumentCount
            FROM Finance.FinancialSourceReview f
            OUTER APPLY (
                SELECT TOP (1) p.PaymentId,b.PolicyBindTransactionId,COUNT(*) OVER() AS Matches
                FROM Accounting.PolicyAccountingState s
                JOIN Accounting.PolicyCreatedEvent e ON e.TenantId=s.TenantId AND e.PolicyCreatedEventId=s.PolicyCreatedEventId AND e.PolicyId=s.PolicyId AND e.PolicyTermId=s.PolicyTermId AND e.IsDeleted=0
                JOIN Submissions.PolicyBindTransaction b ON b.TenantId=e.TenantId AND b.PolicyBindTransactionId=e.PolicyBindTransactionId AND b.PolicyId=e.PolicyId AND b.IsDeleted=0
                JOIN Billing.Invoice i ON i.TenantId=s.TenantId AND i.InvoiceId=s.InvoiceId AND i.PolicyId=s.PolicyId AND i.PolicyTermId=s.PolicyTermId AND i.CurrencyCode=s.CurrencyCode AND i.IsDeleted=0
                LEFT JOIN Billing.PaymentApplication pa ON f.SourceKind=N'Invoice payment application' AND pa.InvoiceId=i.InvoiceId AND pa.PaymentApplicationId=f.SourceId
                LEFT JOIN Billing.AgencyBillReceivable r ON f.SourceKind IN(N'PaymentAllocation',N'PaymentAllocationReversal') AND r.TenantId=s.TenantId AND r.AgencyBillReceivableId=s.AgencyBillReceivableId AND r.SourceInvoiceId=i.InvoiceId AND r.PolicyId=s.PolicyId AND r.PolicyTermId=s.PolicyTermId AND r.AccountId=i.AccountId AND r.CurrencyCode=i.CurrencyCode AND r.IsDeleted=0
                LEFT JOIN Billing.AgencyBillPaymentAllocation a ON a.TenantId=r.TenantId AND a.AgencyBillReceivableId=r.AgencyBillReceivableId AND a.AgencyBillPaymentAllocationId=f.SourceId AND a.IsDeleted=0
                JOIN Billing.Payment p ON p.TenantId=i.TenantId AND p.PaymentId=COALESCE(pa.PaymentId,a.PaymentId) AND p.AccountId=i.AccountId AND p.CurrencyCode=i.CurrencyCode AND p.IsDeleted=0
                WHERE s.TenantId=f.TenantId AND s.PolicyId=f.PolicyId AND s.IsDeleted=0 AND s.StatusCode=N'Synchronized'
            ) evidence
            OUTER APPLY (SELECT evidence.PaymentId,evidence.PolicyBindTransactionId WHERE evidence.Matches=1) link
            WHERE f.TenantId=@TenantId AND (@IncludeCommissions=1 OR f.IsCommission=0)
            ORDER BY CASE WHEN Review IS NOT NULL OR ControlStatus IN (N'Unbalanced journal',N'Missing journal lines',N'GL mismatch') THEN 0 ELSE 1 END,
                     PolicyNumber,SourceKind,SourceId,JournalEntryId;
            """;
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return (await cn.QueryAsync<FinancialSourceDto>(new CommandDefinition(sql,
            new { TenantId = tenantId, IncludeCommissions = includeCommissions }, cancellationToken: cancellationToken))).AsList();
    }

    public async Task<TrialBalanceSnapshotDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleOrDefaultAsync<TrialBalanceSnapshotDto>(new CommandDefinition(
            $"SELECT {Columns} FROM Finance.TrialBalanceSnapshot WHERE TrialBalanceSnapshotId=@Id AND IsDeleted=0;", new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<PagedResult<TrialBalanceSnapshotDto>> SearchAsync(Guid tenantId, string? searchTerm, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        pageNumber = Math.Max(1, pageNumber);
        pageSize = Math.Clamp(pageSize, 1, 500);
        var sql = RepositorySql.BuildPagedSearchSql("Finance.TrialBalanceSnapshot", Columns,
            "AccountCode LIKE '%' + @SearchTerm + '%' OR AccountName LIKE '%' + @SearchTerm + '%'", "SnapshotDate DESC, AccountCode, TrialBalanceSnapshotId");
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql, new { TenantId = tenantId, SearchTerm = searchTerm, Offset = (long)(pageNumber - 1) * pageSize, PageSize = pageSize }, cancellationToken: cancellationToken));
        var items = (await multi.ReadAsync<TrialBalanceSnapshotDto>()).AsList();
        return new PagedResult<TrialBalanceSnapshotDto> { Items = items, TotalCount = await multi.ReadSingleAsync<int>(), PageNumber = pageNumber, PageSize = pageSize };
    }

    public Task<Guid> CreateAsync(CreateTrialBalanceSnapshotRequest request, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("Capture a complete trial balance from the general ledger.");

    public Task UpdateAsync(Guid id, UpdateTrialBalanceSnapshotRequest request, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("Captured balances cannot be edited. Correct the source journal instead.");
}