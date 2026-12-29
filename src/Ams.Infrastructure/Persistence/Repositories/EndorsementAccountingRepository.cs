using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.Billing;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class EndorsementAccountingRepository(ISqlConnectionFactory factory) : IEndorsementAccountingRepository
{
    private const string ApplyCreditSql = """
SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN;
EXEC Billing.ApplyEndorsementCredit @TenantId=@TenantId,@AllocationId=@AllocationId,@CreditId=@CreditId,@InstallmentId=@InstallmentId,@Amount=@Amount,@UserId=@UserId,@Notes=@Notes,@Reverse=@Reverse;
UPDATE s SET OutstandingBalance=COALESCE((SELECT SUM(i.BalanceAmount) FROM Billing.Invoice i WHERE i.TenantId=s.TenantId AND i.PolicyId=s.PolicyId AND i.PolicyTermId=s.PolicyTermId AND i.CurrencyCode=s.CurrencyCode AND i.IsDeleted=0),0),
    ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId
FROM Accounting.PolicyAccountingState s
WHERE s.TenantId=@TenantId AND s.IsDeleted=0 AND
    (EXISTS(SELECT 1 FROM Billing.EndorsementCredit c WHERE c.TenantId=s.TenantId AND c.CreditId=@CreditId AND c.PolicyId=s.PolicyId AND c.CurrencyCode=s.CurrencyCode AND c.IsDeleted=0)
    OR EXISTS(SELECT 1 FROM Billing.EndorsementCreditAllocation a JOIN Billing.AgencyBillReceivable r ON r.TenantId=a.TenantId AND r.AgencyBillReceivableId=a.AgencyBillReceivableId AND r.IsDeleted=0
        WHERE a.TenantId=s.TenantId AND a.AllocationId=@AllocationId AND a.CreditId=@CreditId AND a.IsDeleted=0 AND r.PolicyId=s.PolicyId AND r.CurrencyCode=s.CurrencyCode));
COMMIT;
""";

    public async Task<IReadOnlyList<EndorsementChartAccountDto>> GetChartAccountsAsync(Guid tenantId, CancellationToken ct)
    {
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        return (await cn.QueryAsync<EndorsementChartAccountDto>(new CommandDefinition("SELECT AccountCode,MAX(AccountName) AccountName FROM Finance.ChartOfAccount WHERE TenantId=@tenantId AND IsPostable=1 AND IsActive=1 AND IsDeleted=0 GROUP BY AccountCode HAVING COUNT(*)=1 ORDER BY AccountCode;", new { tenantId }, cancellationToken: ct))).AsList();
    }

    public async Task<IReadOnlyList<EndorsementAccountingOption>> GetOptionsAsync(Guid tenantId, CancellationToken ct)
    {
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        return (await cn.QueryAsync<EndorsementAccountingOption>(new CommandDefinition("SELECT PolicyAccountingOptionId,TenantId,OptionGroupCode,OptionCode,DisplayName,TextValue,NumericValue,IsDefault FROM Accounting.PolicyAccountingOption WHERE TenantId=@tenantId AND IsActive=1 AND IsDeleted=0 AND OptionGroupCode IN(N'GLAccount',N'Installment',N'PaymentTerms',N'EndorsementDirectBill') ORDER BY OptionGroupCode,SortOrder;", new { tenantId }, cancellationToken: ct))).AsList();
    }

    public async Task UpdateOptionAsync(Guid optionId, UpdateEndorsementAccountingOptionRequest request, Guid? userId, CancellationToken ct)
    {
        const string sql = """
SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN;
DECLARE @Group nvarchar(80),@Code nvarchar(100);
SELECT @Group=OptionGroupCode,@Code=OptionCode FROM Accounting.PolicyAccountingOption WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND PolicyAccountingOptionId=@optionId AND IsActive=1 AND IsDeleted=0;
IF @Group IS NULL OR @Group NOT IN(N'GLAccount',N'Installment',N'PaymentTerms',N'EndorsementDirectBill') THROW 52540,N'Editable accounting setting not found.',1;
IF @Group=N'GLAccount' AND (SELECT COUNT(*) FROM Finance.ChartOfAccount WHERE TenantId=@TenantId AND AccountCode=@TextValue AND IsActive=1 AND IsPostable=1 AND IsDeleted=0)<>1 THROW 52541,N'Select a uniquely mapped active postable chart account.',1;
IF @Group IN(N'Installment',N'PaymentTerms') AND (@NumericValue IS NULL OR @NumericValue<>FLOOR(@NumericValue) OR @NumericValue<0 OR @NumericValue>3650 OR (@Code=N'DefaultCount' AND (@NumericValue<1 OR @NumericValue>120))) THROW 52542,N'Enter valid whole days or an installment count from 1 to 120.',1;
IF @Group=N'EndorsementDirectBill'
BEGIN
    IF @IsDefault=0 THROW 52543,N'Select a treatment rather than clearing the current treatment.',1;
    UPDATE Accounting.PolicyAccountingOption SET IsDefault=0,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@userId WHERE TenantId=@TenantId AND OptionGroupCode=@Group AND IsDeleted=0;
END;
UPDATE Accounting.PolicyAccountingOption SET TextValue=CASE WHEN @Group=N'GLAccount' THEN @TextValue ELSE TextValue END,NumericValue=CASE WHEN @Group IN(N'Installment',N'PaymentTerms') THEN @NumericValue ELSE NumericValue END,IsDefault=CASE WHEN @Group=N'EndorsementDirectBill' THEN 1 ELSE IsDefault END,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@userId WHERE TenantId=@TenantId AND PolicyAccountingOptionId=@optionId;
COMMIT;
""";
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { request.TenantId, optionId, request.TextValue, request.NumericValue, request.IsDefault, userId }, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<EndorsementCreditDto>> GetCreditsAsync(Guid tenantId, CancellationToken ct)
    {
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        return (await cn.QueryAsync<EndorsementCreditDto>(new CommandDefinition("SELECT c.CreditId,c.EndorsementId,c.PolicyId,c.AccountId,c.JournalEntryId,c.CurrencyCode,c.OriginalAmount,c.AppliedAmount,c.BalanceAmount,c.CreatedDateUtc,a.AccountName FROM Billing.EndorsementCredit c JOIN Client.Account a ON a.TenantId=c.TenantId AND a.AccountId=c.AccountId AND a.IsDeleted=0 WHERE c.TenantId=@tenantId AND c.IsDeleted=0 ORDER BY c.CreatedDateUtc DESC;", new { tenantId }, cancellationToken: ct))).AsList();
    }

    public async Task<IReadOnlyList<EndorsementCreditTargetDto>> GetTargetsAsync(Guid tenantId, Guid creditId, CancellationToken ct)
    {
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        return (await cn.QueryAsync<EndorsementCreditTargetDto>(new CommandDefinition("SELECT i.AgencyBillInstallmentId,r.ReceivableNumber,i.InstallmentNumber,i.DueDate,i.BalanceAmount FROM Billing.EndorsementCredit c JOIN Billing.AgencyBillReceivable r ON r.TenantId=c.TenantId AND r.AccountId=c.AccountId AND r.CurrencyCode=c.CurrencyCode JOIN Billing.AgencyBillInstallment i ON i.TenantId=r.TenantId AND i.AgencyBillReceivableId=r.AgencyBillReceivableId JOIN Billing.Invoice inv ON inv.TenantId=r.TenantId AND inv.InvoiceId=r.SourceInvoiceId WHERE c.TenantId=@tenantId AND c.CreditId=@creditId AND c.IsDeleted=0 AND r.IsDeleted=0 AND i.IsDeleted=0 AND inv.IsDeleted=0 AND r.BillingTypeCode=N'AgencyBill' AND r.BalanceAmount>0 AND i.BalanceAmount>0 AND inv.BalanceAmount>0 ORDER BY i.DueDate,r.ReceivableNumber,i.InstallmentNumber;", new { tenantId, creditId }, cancellationToken: ct))).AsList();
    }

    public async Task<IReadOnlyList<EndorsementCreditAllocationDto>> GetAllocationsAsync(Guid tenantId, Guid creditId, CancellationToken ct)
    {
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        return (await cn.QueryAsync<EndorsementCreditAllocationDto>(new CommandDefinition("SELECT AllocationId,AgencyBillInstallmentId,Amount,JournalEntryId,ReversalJournalEntryId,CreatedDateUtc,Notes FROM Billing.EndorsementCreditAllocation WHERE TenantId=@tenantId AND CreditId=@creditId AND IsDeleted=0 ORDER BY CreatedDateUtc DESC;", new { tenantId, creditId }, cancellationToken: ct))).AsList();
    }

    public async Task AllocateAsync(Guid creditId, AllocateEndorsementCreditRequest request, Guid? userId, CancellationToken ct)
    {
        if (request.AllocationId == Guid.Empty || request.AgencyBillInstallmentId == Guid.Empty) throw new ArgumentException("Allocation and installment IDs are required.");
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        await cn.ExecuteAsync(new CommandDefinition(ApplyCreditSql, new { request.TenantId, request.AllocationId, CreditId = creditId, InstallmentId = request.AgencyBillInstallmentId, request.Amount, UserId = userId, request.Notes, Reverse = false }, cancellationToken: ct));
    }

    public async Task ReverseAsync(Guid tenantId, Guid creditId, Guid allocationId, Guid? userId, CancellationToken ct)
    {
        using var cn = await factory.CreateOpenConnectionAsync(ct);
        await cn.ExecuteAsync(new CommandDefinition("Billing.ApplyEndorsementCredit", new { tenantId, allocationId, creditId, InstallmentId = Guid.Empty, Amount = 1m, userId, Notes = "Reverse endorsement credit allocation", Reverse = true }, commandType: System.Data.CommandType.StoredProcedure, cancellationToken: ct));
    }
}
