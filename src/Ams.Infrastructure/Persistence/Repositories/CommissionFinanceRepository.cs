using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class CommissionFinanceRepository(ISqlConnectionFactory connectionFactory) : ICommissionFinanceRepository
{
    public async Task<Guid?> GetResourceTenantAsync(string resourceKind, Guid id, CancellationToken cancellationToken = default)
    {
        if (resourceKind == "PlanVersion")
        {
            using var versionConnection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
            return await versionConnection.ExecuteScalarAsync<Guid?>(new CommandDefinition("SELECT p.TenantId FROM Commission.CommissionPlanVersion v JOIN Commission.CommissionPlan p ON p.CommissionPlanId=v.CommissionPlanId WHERE v.CommissionPlanVersionId=@Id AND p.IsDeleted=0;", new { Id = id }, cancellationToken: cancellationToken));
        }
        var (table, key) = resourceKind switch
        {
            "Payee" => ("Commission.CommissionPayee", "PayeeId"),
            "Plan" => ("Commission.CommissionPlan", "CommissionPlanId"),
            "Transaction" => ("Commission.CommissionTransaction", "TransactionId"),
            "Ledger" => ("Commission.CommissionLedger", "CommissionId"),
            "Payout" => ("Commission.CommissionPayout", "PayoutId"),
            "Statement" => ("Commission.CommissionPayoutStatement", "StatementId"),
            "PayoutBatch" => ("Commission.CommissionPayoutBatch", "PayoutBatchId"),
            "Accrual" => ("Commission.CommissionAccrualEntry", "AccrualEntryId"),
            "Clawback" => ("Commission.CommissionClawback", "ClawbackId"),
            "Dispute" => ("Commission.CommissionDispute", "DisputeId"),
            "Exception" => ("Commission.CommissionException", "ExceptionId"),
            "SplitRule" => ("Commission.CommissionSplitRule", "SplitRuleId"),
            "Calculation" => ("Commission.CommissionCalculationResult", "CalculationResultId"),
            "Forecast" => ("Commission.CommissionForecast", "ForecastId"),
            "Scenario" => ("Commission.CommissionPlannerScenario", "ScenarioId"),
            "Payable" => ("Commission.CommissionPayable", "CommissionPayableId"),
            "Policy" => ("Submissions.BoundPolicy", "PolicyId"),
            "PolicyEndorsement" => ("Policy.PolicyEndorsement", "EndorsementId"),
            "PolicyTransaction" => ("Policy.PolicyTransaction", "PolicyTransactionId"),
            "Invoice" => ("Billing.Invoice", "InvoiceId"),
            "Payment" => ("Billing.Payment", "PaymentId"),
            "Account" => ("Client.Account", "AccountId"),
            "Agreement" => ("Sales.Agreement", "AgreementId"),
            "Journal" => ("Finance.JournalEntry", "JournalEntryId"),
            "GLAccount" => ("Finance.GLAccount", "GLAccountId"),
            _ => throw new ArgumentOutOfRangeException(nameof(resourceKind))
        };
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.ExecuteScalarAsync<Guid?>(new CommandDefinition($"SELECT TenantId FROM {table} WHERE {key}=@Id AND IsDeleted=0;", new { Id = id }, cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyList<CommissionFinanceOptionDto>> GetOptionsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = """
SELECT OptionGroupCode GroupCode,OptionCode Code,DisplayName Label FROM Commission.CommissionAccountingOption WHERE TenantId=@TenantId AND IsDeleted=0 AND IsActive=1
UNION ALL SELECT N'PayoutBatchStatus',s.StatusName,s.StatusName FROM Master.StatusCode s JOIN Master.StatusCategory c ON c.StatusCategoryId=s.StatusCategoryId WHERE c.CategoryCode=N'COMMISSION_PAYOUT' AND s.IsActive=1
UNION ALL SELECT N'Currency',CurrencyCode,CurrencyName FROM Master.Currency WHERE IsActive=1;
""";
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return (await cn.QueryAsync<CommissionFinanceOptionDto>(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: cancellationToken))).AsList();
    }

    public async Task<IReadOnlyList<CommissionFinanceLinkDto>> GetLedgerLinksAsync(Guid tenantId, Guid ledgerId, CancellationToken cancellationToken = default)
    {
        const string sql = """
DECLARE @Policies TABLE(PolicyId UNIQUEIDENTIFIER PRIMARY KEY);
INSERT @Policies SELECT DISTINCT p.PolicyId FROM Commission.CommissionExpectedReceivable e JOIN Submissions.BoundPolicy p ON p.TenantId=e.TenantId AND p.PolicyId=e.PolicyId AND p.IsDeleted=0 WHERE e.TenantId=@TenantId AND e.SourceLedgerId=@LedgerId AND e.IsDeleted=0;
IF NOT EXISTS(SELECT 1 FROM @Policies)
    INSERT @Policies SELECT CONVERT(uniqueidentifier,MIN(CONVERT(nvarchar(36),p.PolicyId))) FROM Commission.CommissionLedger l JOIN Submissions.BoundPolicy p ON p.TenantId=l.TenantId AND p.PolicyNumber=l.PolicyNumber AND p.IsDeleted=0 WHERE l.TenantId=@TenantId AND l.CommissionId=@LedgerId AND l.IsDeleted=0 HAVING COUNT(DISTINCT p.PolicyId)=1;
SELECT N'Policy' Kind,p.PolicyId EntityId,p.PolicyNumber Label,p.Status StatusCode FROM Submissions.BoundPolicy p JOIN @Policies ids ON ids.PolicyId=p.PolicyId WHERE p.TenantId=@TenantId
UNION ALL SELECT N'Account',a.AccountId,a.AccountName,CAST(NULL AS nvarchar(50)) FROM Client.Account a WHERE a.TenantId=@TenantId AND a.IsDeleted=0 AND EXISTS(SELECT 1 FROM Submissions.BoundPolicy p JOIN @Policies ids ON ids.PolicyId=p.PolicyId WHERE p.TenantId=a.TenantId AND p.AccountId=a.AccountId)
UNION ALL SELECT N'Invoice',i.InvoiceId,i.InvoiceNumber,i.StatusCode FROM Billing.Invoice i JOIN @Policies ids ON ids.PolicyId=i.PolicyId WHERE i.TenantId=@TenantId AND i.IsDeleted=0
UNION ALL SELECT N'Payment',p.PaymentId,p.PaymentNumber,p.StatusCode FROM Billing.Payment p WHERE p.TenantId=@TenantId AND p.IsDeleted=0 AND EXISTS(SELECT 1 FROM Billing.AgencyBillPaymentAllocation a JOIN Billing.AgencyBillReceivable r ON r.TenantId=a.TenantId AND r.AgencyBillReceivableId=a.AgencyBillReceivableId JOIN @Policies ids ON ids.PolicyId=r.PolicyId WHERE a.TenantId=p.TenantId AND a.PaymentId=p.PaymentId AND a.IsDeleted=0 AND r.IsDeleted=0)
UNION ALL SELECT N'Journal',j.JournalEntryId,j.EntryNumber,j.StatusCode FROM Finance.JournalEntry j JOIN @Policies ids ON ids.PolicyId=j.PolicyId WHERE j.TenantId=@TenantId AND j.IsDeleted=0;
""";
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return (await cn.QueryAsync<CommissionFinanceLinkDto>(new CommandDefinition(sql, new { TenantId = tenantId, LedgerId = ledgerId }, cancellationToken: cancellationToken))).AsList();
    }
}
