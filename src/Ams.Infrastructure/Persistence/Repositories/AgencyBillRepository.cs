using System.Data;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Billing;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class AgencyBillRepository(ISqlConnectionFactory connectionFactory) : IAgencyBillRepository
{
    public async Task<AgencyBillWorkspaceDto> GetWorkspaceAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = """
SELECT AgencyBillOptionId,TenantId,OptionGroupCode,OptionCode,DisplayName,Description,NumericValue,IsDefault,IsActive,SortOrder FROM Billing.AgencyBillOption WHERE TenantId=@TenantId AND IsDeleted=0 AND IsActive=1 ORDER BY OptionGroupCode,SortOrder,DisplayName;
SELECT AgencyBillReceivableId,TenantId,ReceivableNumber,SourceTypeCode,SourceInvoiceId,PolicyId,PolicyTermId,AccountId,CarrierId,BillingTypeCode,CurrencyCode,TransactionDate,DueDate,OriginalAmount,AllocatedAmount,AdjustedAmount,BalanceAmount,StatusCode,DelinquencyStageCode,FinanceCompanyId,Notes,CreatedDateUtc FROM Billing.AgencyBillReceivable WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY DueDate,ReceivableNumber;
SELECT AgencyBillInstallmentId,TenantId,AgencyBillReceivableId,InstallmentNumber,DueDate,InstallmentAmount,AllocatedAmount,BalanceAmount,StatusCode,GraceDate FROM Billing.AgencyBillInstallment WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY DueDate,InstallmentNumber;
SELECT AgencyBillPaymentAllocationId,TenantId,PaymentId,AgencyBillReceivableId,AgencyBillInstallmentId,AllocationAmount,AllocationDateUtc,StatusCode,ReversalOfAllocationId,Notes FROM Billing.AgencyBillPaymentAllocation WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY AllocationDateUtc DESC;
SELECT PremiumTrustTransactionId,TenantId,TrustAccountCode,TransactionTypeCode,AgencyBillReceivableId,PaymentId,PaymentAllocationId,TransactionDate,Amount,DirectionCode,ReferenceNumber,StatusCode,ReversalOfTransactionId FROM Billing.PremiumTrustTransaction WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY TransactionDate DESC,CreatedDateUtc DESC;
SELECT AgencyBillLateNoticeId,TenantId,AgencyBillReceivableId,AgencyBillInstallmentId,NoticeLevelCode,NoticeDateUtc,DeliveryMethodCode,RecipientAddress,AmountDue,DueDate,StatusCode,DeliveryReference FROM Billing.AgencyBillLateNotice WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY NoticeDateUtc DESC;
SELECT NonPaymentCancellationReferralId,TenantId,ReferralNumber,AgencyBillReceivableId,PolicyId,PolicyCancellationId,ReferralDateUtc,RequestedEffectiveDate,AmountDue,StatusCode,ReviewNotes,ReviewedDateUtc,ReviewedByUserId FROM Billing.NonPaymentCancellationReferral WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY ReferralDateUtc DESC;
SELECT AgencyBillReconciliationId,TenantId,ReconciliationNumber,StatementReference,StatementDate,PeriodStartDate,PeriodEndDate,StatementAmount,SubledgerAmount,VarianceAmount,StatusCode,CompletedDateUtc FROM Billing.AgencyBillReconciliation WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY StatementDate DESC;
SELECT FinanceCompanyId,TenantId,CompanyCode,CompanyName,ContactName,EmailAddress,PhoneNumber,RemittanceInstructions,IsActive FROM Billing.FinanceCompany WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY CompanyName;
SELECT FinanceAgreementId,TenantId,AgencyBillReceivableId,FinanceCompanyId,AgreementNumber,FinancedAmount,DownPaymentAmount,FundingStatusCode,ExpectedFundingDate,FundedDate,CancellationProtectionDate,StatusCode FROM Billing.FinanceAgreement WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY CreatedDateUtc DESC;
SELECT p.PaymentId,p.AccountId,p.PaymentNumber,p.PaymentDate,p.CurrencyCode,p.Amount-COALESCE(a.Amount,0)-COALESCE(pa.Amount,0) AvailableAmount FROM Billing.Payment p OUTER APPLY(SELECT SUM(CASE WHEN x.StatusCode=N'Applied' THEN x.AllocationAmount ELSE -x.AllocationAmount END) Amount FROM Billing.AgencyBillPaymentAllocation x WHERE x.TenantId=p.TenantId AND x.PaymentId=p.PaymentId AND x.IsDeleted=0)a OUTER APPLY(SELECT SUM(x.AppliedAmount) Amount FROM Billing.PaymentApplication x WHERE x.PaymentId=p.PaymentId)pa WHERE p.TenantId=@TenantId AND p.IsDeleted=0 AND p.StatusCode=N'Applied' AND p.Amount-COALESCE(a.Amount,0)-COALESCE(pa.Amount,0)>0 ORDER BY p.PaymentDate,p.PaymentNumber;
SELECT AgencyBillReconciliationLineId,TenantId,AgencyBillReconciliationId,AgencyBillReceivableId,PaymentAllocationId,StatementLineReference,StatementAmount,SubledgerAmount,VarianceAmount,MatchStatusCode,ExceptionReason FROM Billing.AgencyBillReconciliationLine WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY CreatedDateUtc;
SELECT COALESCE(SUM(OriginalAmount+AdjustedAmount),0) TotalReceivable,COALESCE(SUM(AllocatedAmount),0) TotalAllocated,COALESCE(SUM(BalanceAmount),0) OpenBalance,(SELECT COALESCE(SUM(CASE DirectionCode WHEN N'Credit' THEN Amount ELSE -Amount END),0) FROM Billing.PremiumTrustTransaction WHERE TenantId=@TenantId AND IsDeleted=0 AND StatusCode=N'Posted') PremiumTrustBalance,(SELECT COALESCE(SUM(VarianceAmount),0) FROM Billing.AgencyBillReconciliation WHERE TenantId=@TenantId AND IsDeleted=0 AND StatusCode<>N'Completed') ReconciliationVariance,SUM(CASE WHEN BalanceAmount>0 AND DueDate<CONVERT(date,SYSUTCDATETIME()) THEN 1 ELSE 0 END) PastDueCount,(SELECT COUNT(1) FROM Billing.AgencyBillLateNotice WHERE TenantId=@TenantId AND IsDeleted=0 AND StatusCode IN(N'Prepared',N'Queued')) OpenLateNoticeCount,(SELECT COUNT(1) FROM Billing.NonPaymentCancellationReferral WHERE TenantId=@TenantId AND IsDeleted=0 AND StatusCode=N'PendingReview') PendingReferralCount,(SELECT COUNT(1) FROM Billing.FinanceAgreement WHERE TenantId=@TenantId AND IsDeleted=0 AND FundingStatusCode=N'Pending' AND StatusCode=N'Active') PendingFinanceAgreementCount FROM Billing.AgencyBillReceivable WHERE TenantId=@TenantId AND IsDeleted=0;
""";
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var multi = await cn.QueryMultipleAsync(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: cancellationToken));
        var options = (await multi.ReadAsync<AgencyBillOptionDto>()).AsList();
        var receivables = (await multi.ReadAsync<AgencyBillReceivableDto>()).AsList();
        var installments = (await multi.ReadAsync<AgencyBillInstallmentDto>()).AsList();
        var allocations = (await multi.ReadAsync<AgencyBillPaymentAllocationDto>()).AsList();
        var trust = (await multi.ReadAsync<PremiumTrustTransactionDto>()).AsList();
        var notices = (await multi.ReadAsync<AgencyBillLateNoticeDto>()).AsList();
        var referrals = (await multi.ReadAsync<NonPaymentCancellationReferralDto>()).AsList();
        var reconciliations = (await multi.ReadAsync<AgencyBillReconciliationDto>()).AsList();
        var companies = (await multi.ReadAsync<FinanceCompanyDto>()).AsList();
        var agreements = (await multi.ReadAsync<FinanceAgreementDto>()).AsList();
        var availablePayments = (await multi.ReadAsync<AgencyBillAvailablePaymentDto>()).AsList();
        var reconciliationLines = (await multi.ReadAsync<AgencyBillReconciliationLineDto>()).AsList();
        var summary = await multi.ReadSingleAsync<AgencyBillSummaryDto>();
        return new(options, receivables, installments, allocations, trust, notices, referrals, reconciliations, companies, agreements, summary, availablePayments, reconciliationLines);
    }

    public async Task<AgencyBillSynchronizationResultDto> SynchronizeAsync(SynchronizeAgencyBillRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = """
SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @R INT=0,@I INT=0,@GraceDays INT;
SELECT @GraceDays=CONVERT(int,NumericValue) FROM Billing.AgencyBillOption WHERE TenantId=@TenantId AND OptionGroupCode=N'PaymentTerms' AND OptionCode=N'GraceDays' AND IsActive=1 AND IsDeleted=0 AND NumericValue=FLOOR(NumericValue);
IF @GraceDays IS NULL OR @GraceDays NOT BETWEEN 0 AND 90 THROW 51000,N'Configure valid installment grace days before synchronization.',1;
INSERT Billing.AgencyBillReceivable(AgencyBillReceivableId,TenantId,ReceivableNumber,SourceTypeCode,SourceInvoiceId,PolicyId,PolicyTermId,AccountId,BillingTypeCode,CurrencyCode,TransactionDate,DueDate,OriginalAmount,AllocatedAmount,AdjustedAmount,StatusCode,DelinquencyStageCode,CreatedDateUtc,CreatedByUserId,IsDeleted)
SELECT NEWID(),i.TenantId,CONCAT(N'ABR-',REPLACE(CONVERT(NVARCHAR(36),i.InvoiceId),N'-',N'')),N'BillingInvoice',i.InvoiceId,i.PolicyId,i.PolicyTermId,i.AccountId,N'AgencyBill',i.CurrencyCode,i.InvoiceDate,i.DueDate,i.TotalAmount,i.TotalAmount-i.BalanceAmount,0,CASE WHEN i.BalanceAmount=0 THEN N'Paid' WHEN i.BalanceAmount<i.TotalAmount THEN N'PartiallyPaid' ELSE N'Open' END,N'Current',SYSUTCDATETIME(),@UserId,0
FROM Billing.Invoice i WITH(UPDLOCK,HOLDLOCK) WHERE i.TenantId=@TenantId AND i.IsDeleted=0 AND REPLACE(i.BillingTypeCode,N' ',N'')=N'AgencyBill' AND i.TotalAmount>=0 AND i.BalanceAmount BETWEEN 0 AND i.TotalAmount AND i.StatusCode NOT IN(N'Draft',N'Voided',N'Void',N'Cancelled') AND i.InvoiceDate IS NOT NULL AND i.DueDate IS NOT NULL AND (@FromDate IS NULL OR i.InvoiceDate>=@FromDate) AND (@ThroughDate IS NULL OR i.InvoiceDate<=@ThroughDate) AND NOT EXISTS(SELECT 1 FROM Billing.AgencyBillReceivable r WITH(UPDLOCK,HOLDLOCK) WHERE r.TenantId=i.TenantId AND r.SourceInvoiceId=i.InvoiceId AND r.IsDeleted=0); SET @R=@@ROWCOUNT;
INSERT Billing.AgencyBillInstallment(AgencyBillInstallmentId,TenantId,AgencyBillReceivableId,InstallmentNumber,DueDate,InstallmentAmount,AllocatedAmount,StatusCode,GraceDate,CreatedDateUtc,CreatedByUserId,IsDeleted)
SELECT NEWID(),r.TenantId,r.AgencyBillReceivableId,1,r.DueDate,r.OriginalAmount+r.AdjustedAmount,r.AllocatedAmount,CASE WHEN r.BalanceAmount<=0 THEN N'Paid' WHEN r.AllocatedAmount>0 THEN N'PartiallyPaid' WHEN r.DueDate<CONVERT(date,SYSUTCDATETIME()) THEN N'PastDue' ELSE N'Scheduled' END,DATEADD(day,@GraceDays,r.DueDate),SYSUTCDATETIME(),@UserId,0 FROM Billing.AgencyBillReceivable r WHERE r.TenantId=@TenantId AND r.IsDeleted=0 AND r.BillingTypeCode=N'AgencyBill' AND r.OriginalAmount+r.AdjustedAmount>=r.AllocatedAmount AND NOT EXISTS(SELECT 1 FROM Billing.AgencyBillInstallment i WHERE i.TenantId=r.TenantId AND i.AgencyBillReceivableId=r.AgencyBillReceivableId AND i.IsDeleted=0); SET @I=@@ROWCOUNT;
INSERT Billing.AgencyBillAuditEvent(AgencyBillAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,NewValueJson,ActorUserId,CreatedDateUtc) VALUES(NEWID(),@TenantId,N'Synchronization',@TenantId,N'Completed',N'Agency-bill invoice balances synchronized without creating historical cash postings.',JSON_OBJECT(N'ReceivablesCreated':@R,N'InstallmentsCreated':@I),@UserId,SYSUTCDATETIME());
COMMIT; SELECT @R ReceivablesCreated,@I InstallmentsCreated,0 AllocationsCreated,0 TrustTransactionsCreated;
""";
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleAsync<AgencyBillSynchronizationResultDto>(new CommandDefinition(sql, new { request.TenantId, request.FromDate, request.ThroughDate, request.UserId }, cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyList<AgencyBillInstallmentDto>> CreateInstallmentScheduleAsync(CreateAgencyBillInstallmentScheduleRequest request, CancellationToken cancellationToken = default)
    {
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var tx = cn.BeginTransaction(IsolationLevel.Serializable);
        try
        {
            var configured = await cn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM Billing.AgencyBillOption WHERE TenantId=@TenantId AND OptionGroupCode=N'InstallmentFrequency' AND NumericValue=@FrequencyMonths AND IsActive=1 AND IsDeleted=0;", new { request.TenantId, request.FrequencyMonths }, tx, cancellationToken: cancellationToken));
            if (configured == 0) throw new InvalidOperationException("Select a configured installment frequency.");
            var balance = await cn.QuerySingleOrDefaultAsync<decimal?>(new CommandDefinition("SELECT BalanceAmount FROM Billing.AgencyBillReceivable WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AgencyBillReceivableId=@Id AND IsDeleted=0 AND BillingTypeCode=N'AgencyBill' AND AllocatedAmount=0 AND AdjustedAmount=0 AND NOT EXISTS(SELECT 1 FROM Billing.AgencyBillPaymentAllocation a WHERE a.TenantId=@TenantId AND a.AgencyBillReceivableId=@Id);", new { request.TenantId, Id = request.AgencyBillReceivableId }, tx, cancellationToken: cancellationToken));
            if (balance is null) throw new InvalidOperationException("Only an untouched agency-bill receivable can be rescheduled. Payment history must be preserved.");
            var amounts = AgencyBillRules.SplitInstallments(balance.Value, request.InstallmentCount);
            var existing = await cn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(1) FROM Billing.AgencyBillInstallment WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AgencyBillReceivableId=@Id AND IsDeleted=0;", new { request.TenantId, Id = request.AgencyBillReceivableId }, tx, cancellationToken: cancellationToken));
            if (existing > 1) throw new InvalidOperationException("The receivable already has an installment schedule.");
            await cn.ExecuteAsync(new CommandDefinition("UPDATE Billing.AgencyBillInstallment SET IsDeleted=1,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND AgencyBillReceivableId=@Id AND IsDeleted=0;", new { request.TenantId, Id = request.AgencyBillReceivableId, request.UserId }, tx, cancellationToken: cancellationToken));
            const string insert = "INSERT Billing.AgencyBillInstallment(AgencyBillInstallmentId,TenantId,AgencyBillReceivableId,InstallmentNumber,DueDate,InstallmentAmount,AllocatedAmount,StatusCode,GraceDate,CreatedDateUtc,CreatedByUserId,IsDeleted) VALUES(NEWID(),@TenantId,@Id,@Number,@DueDate,@Amount,0,N'Scheduled',DATEADD(day,@GraceDays,@DueDate),SYSUTCDATETIME(),@UserId,0);";
            for (var index = 0; index < amounts.Count; index++) await cn.ExecuteAsync(new CommandDefinition(insert, new { request.TenantId, Id = request.AgencyBillReceivableId, Number = index + 1, DueDate = request.FirstDueDate.AddMonths(index * request.FrequencyMonths), Amount = amounts[index], request.GraceDays, request.UserId }, tx, cancellationToken: cancellationToken));
            await AuditAsync(cn, tx, request.TenantId, "Receivable", request.AgencyBillReceivableId, "InstallmentScheduleCreated", $"Created {amounts.Count} installments.", request.UserId, cancellationToken);
            tx.Commit();
        }
        catch { tx.Rollback(); throw; }
        return await GetInstallmentsAsync(request.TenantId, request.AgencyBillReceivableId, cancellationToken);
    }

    public Task<Guid> AllocatePaymentAsync(AllocateAgencyBillPaymentRequest request, CancellationToken cancellationToken = default)
        => ExecuteGuidAsync(AllocationSql, new { request.TenantId, request.PaymentId, ReceivableId = request.AgencyBillReceivableId, InstallmentId = request.AgencyBillInstallmentId, request.AllocationAmount, request.Notes, request.UserId, request.IdempotencyKey }, cancellationToken);

    public Task<Guid> ReverseAllocationAsync(ReverseAgencyBillPaymentAllocationRequest request, CancellationToken cancellationToken = default)
        => ExecuteGuidAsync(ReversalSql, new { request.TenantId, AllocationId = request.AgencyBillPaymentAllocationId, request.Reason, request.UserId }, cancellationToken);

    public async Task<AgencyBillDelinquencyRunResultDto> RunDelinquencyAsync(RunAgencyBillDelinquencyRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = """
SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN;
DECLARE @Evaluated INT,@Notices INT=0,@Referrals INT=0,@First decimal(18,4),@Final decimal(18,4),@Referral decimal(18,4),@Delivery nvarchar(40);
SELECT @First=MAX(CASE WHEN OptionCode=N'Late1' THEN NumericValue END),@Final=MAX(CASE WHEN OptionCode=N'Late2' THEN NumericValue END),@Referral=MAX(CASE WHEN OptionCode=N'CancellationReview' THEN NumericValue END) FROM Billing.AgencyBillOption WHERE TenantId=@TenantId AND OptionGroupCode=N'DelinquencyStage' AND IsActive=1 AND IsDeleted=0;
IF @First IS NULL OR @Final IS NULL OR @Referral IS NULL OR @First<0 OR @Final<@First OR @Referral<@Final OR @Referral>3650 OR @First<>FLOOR(@First) OR @Final<>FLOOR(@Final) OR @Referral<>FLOOR(@Referral) THROW 51000,N'Configure ascending whole-day delinquency thresholds.',1;
SELECT @Delivery=OptionCode FROM Billing.AgencyBillOption WHERE TenantId=@TenantId AND OptionGroupCode=N'NoticeDeliveryMethod' AND IsDefault=1 AND IsActive=1 AND IsDeleted=0;
IF @@ROWCOUNT<>1 THROW 51000,N'Configure exactly one default notice delivery method.',1;
UPDATE r SET DelinquencyStageCode=CASE WHEN r.BalanceAmount<=0 THEN N'Current' WHEN DATEDIFF(day,r.DueDate,@AsOfDate)>=@Referral THEN N'CancellationReview' WHEN DATEDIFF(day,r.DueDate,@AsOfDate)>=@Final THEN N'Late2' WHEN DATEDIFF(day,r.DueDate,@AsOfDate)>=@First THEN N'Late1' ELSE N'Current' END,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId FROM Billing.AgencyBillReceivable r WHERE r.TenantId=@TenantId AND r.IsDeleted=0 AND r.BillingTypeCode=N'AgencyBill'; SET @Evaluated=@@ROWCOUNT;
UPDATE Billing.AgencyBillInstallment SET StatusCode=CASE WHEN BalanceAmount<=0 THEN N'Paid' WHEN COALESCE(GraceDate,DueDate)<@AsOfDate THEN N'PastDue' WHEN AllocatedAmount>0 THEN N'PartiallyPaid' ELSE N'Scheduled' END,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND IsDeleted=0;
INSERT Billing.AgencyBillLateNotice(AgencyBillLateNoticeId,TenantId,AgencyBillReceivableId,NoticeLevelCode,NoticeDateUtc,DeliveryMethodCode,AmountDue,DueDate,StatusCode,CreatedDateUtc,CreatedByUserId,IsDeleted) SELECT NEWID(),r.TenantId,r.AgencyBillReceivableId,r.DelinquencyStageCode,SYSUTCDATETIME(),@Delivery,r.BalanceAmount,r.DueDate,N'Prepared',SYSUTCDATETIME(),@UserId,0 FROM Billing.AgencyBillReceivable r WHERE r.TenantId=@TenantId AND r.IsDeleted=0 AND r.BillingTypeCode=N'AgencyBill' AND r.BalanceAmount>0 AND r.DelinquencyStageCode IN(N'Late1',N'Late2') AND NOT EXISTS(SELECT 1 FROM Billing.AgencyBillLateNotice n WHERE n.TenantId=r.TenantId AND n.AgencyBillReceivableId=r.AgencyBillReceivableId AND n.NoticeLevelCode=r.DelinquencyStageCode AND n.IsDeleted=0); SET @Notices=@@ROWCOUNT;
INSERT Billing.NonPaymentCancellationReferral(NonPaymentCancellationReferralId,TenantId,ReferralNumber,AgencyBillReceivableId,PolicyId,ReferralDateUtc,RequestedEffectiveDate,AmountDue,StatusCode,CreatedDateUtc,CreatedByUserId,IsDeleted) SELECT NEWID(),r.TenantId,CONCAT(N'NPC-',REPLACE(CONVERT(NVARCHAR(36),NEWID()),N'-',N'')),r.AgencyBillReceivableId,r.PolicyId,SYSUTCDATETIME(),NULL,r.BalanceAmount,N'PendingReview',SYSUTCDATETIME(),@UserId,0 FROM Billing.AgencyBillReceivable r WHERE r.TenantId=@TenantId AND r.IsDeleted=0 AND r.BillingTypeCode=N'AgencyBill' AND r.BalanceAmount>0 AND r.DelinquencyStageCode=N'CancellationReview' AND r.PolicyId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Billing.NonPaymentCancellationReferral x WHERE x.TenantId=r.TenantId AND x.AgencyBillReceivableId=r.AgencyBillReceivableId AND x.StatusCode IN(N'PendingReview',N'Approved') AND x.IsDeleted=0); SET @Referrals=@@ROWCOUNT;
INSERT Billing.AgencyBillAuditEvent(AgencyBillAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,NewValueJson,ActorUserId,CreatedDateUtc) VALUES(NEWID(),@TenantId,N'DelinquencyRun',@TenantId,N'Completed',N'Agency-bill delinquency evaluation completed.',JSON_OBJECT(N'AsOfDate':@AsOfDate,N'Evaluated':@Evaluated,N'NoticesCreated':@Notices,N'ReferralsCreated':@Referrals),@UserId,SYSUTCDATETIME()); COMMIT; SELECT @Evaluated ReceivablesEvaluated,@Notices NoticesCreated,@Referrals ReferralsCreated;
""";
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleAsync<AgencyBillDelinquencyRunResultDto>(new CommandDefinition(sql, new { request.TenantId, request.AsOfDate, request.UserId }, cancellationToken: cancellationToken));
    }

    public Task<Guid> CreateLateNoticeAsync(CreateAgencyBillLateNoticeRequest request, CancellationToken cancellationToken = default)
        => ExecuteGuidAsync("""
SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN;
DECLARE @Id UNIQUEIDENTIFIER=NEWID();
IF NOT EXISTS(SELECT 1 FROM Billing.AgencyBillOption WHERE TenantId=@TenantId AND OptionGroupCode=N'DelinquencyStage' AND OptionCode=@NoticeLevelCode AND NumericValue>0 AND IsActive=1 AND IsDeleted=0) OR NOT EXISTS(SELECT 1 FROM Billing.AgencyBillOption WHERE TenantId=@TenantId AND OptionGroupCode=N'NoticeDeliveryMethod' AND OptionCode=@DeliveryMethodCode AND IsActive=1 AND IsDeleted=0) THROW 51000,N'Select configured notice level and delivery method.',1;
IF @DeliveryMethodCode=N'Email' AND NULLIF(LTRIM(RTRIM(@RecipientAddress)),N'') IS NULL THROW 51000,N'An email recipient is required for an email notice.',1;
IF EXISTS(SELECT 1 FROM Billing.AgencyBillLateNotice WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AgencyBillReceivableId=@ReceivableId AND (AgencyBillInstallmentId=@InstallmentId OR (AgencyBillInstallmentId IS NULL AND @InstallmentId IS NULL)) AND NoticeLevelCode=@NoticeLevelCode AND StatusCode IN(N'Prepared',N'Queued') AND IsDeleted=0) THROW 51000,N'This obligation already has an open notice at the selected level.',1;
INSERT Billing.AgencyBillLateNotice(AgencyBillLateNoticeId,TenantId,AgencyBillReceivableId,AgencyBillInstallmentId,NoticeLevelCode,DeliveryMethodCode,RecipientAddress,AmountDue,DueDate,StatusCode,CreatedDateUtc,CreatedByUserId,IsDeleted)
SELECT @Id,@TenantId,r.AgencyBillReceivableId,@InstallmentId,@NoticeLevelCode,@DeliveryMethodCode,@RecipientAddress,COALESCE(i.BalanceAmount,r.BalanceAmount),COALESCE(i.DueDate,r.DueDate),N'Prepared',SYSUTCDATETIME(),@UserId,0 FROM Billing.AgencyBillReceivable r WITH(UPDLOCK,HOLDLOCK) LEFT JOIN Billing.AgencyBillInstallment i ON i.AgencyBillInstallmentId=@InstallmentId AND i.TenantId=r.TenantId AND i.AgencyBillReceivableId=r.AgencyBillReceivableId AND i.IsDeleted=0 WHERE r.TenantId=@TenantId AND r.AgencyBillReceivableId=@ReceivableId AND r.IsDeleted=0 AND r.BillingTypeCode=N'AgencyBill' AND r.BalanceAmount>0 AND (@InstallmentId IS NULL OR i.AgencyBillInstallmentId IS NOT NULL) AND COALESCE(i.BalanceAmount,r.BalanceAmount)>0 AND COALESCE(i.DueDate,r.DueDate)<CONVERT(date,SYSUTCDATETIME());
IF @@ROWCOUNT<>1 THROW 51000,N'A past-due tenant-scoped receivable or installment is required.',1;
INSERT Billing.AgencyBillAuditEvent(AgencyBillAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,ActorUserId,CreatedDateUtc) VALUES(NEWID(),@TenantId,N'LateNotice',@Id,N'Prepared',N'Late notice prepared; delivery has not occurred.',@UserId,SYSUTCDATETIME()); COMMIT; SELECT @Id;
""", new { request.TenantId, ReceivableId = request.AgencyBillReceivableId, InstallmentId = request.AgencyBillInstallmentId, request.NoticeLevelCode, request.DeliveryMethodCode, request.RecipientAddress, request.UserId }, cancellationToken);

    public Task<Guid> CreateNonPaymentReferralAsync(CreateNonPaymentReferralRequest request, CancellationToken cancellationToken = default)
        => ExecuteGuidAsync("""
SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN;
DECLARE @Id UNIQUEIDENTIFIER=NEWID(),@Number NVARCHAR(50)=CONCAT(N'NPC-',REPLACE(CONVERT(NVARCHAR(36),NEWID()),N'-',N''));
IF @RequestedEffectiveDate<CONVERT(date,SYSUTCDATETIME()) THROW 51000,N'Requested cancellation review date cannot be in the past.',1;
INSERT Billing.NonPaymentCancellationReferral(NonPaymentCancellationReferralId,TenantId,ReferralNumber,AgencyBillReceivableId,PolicyId,ReferralDateUtc,RequestedEffectiveDate,AmountDue,StatusCode,ReviewNotes,CreatedDateUtc,CreatedByUserId,IsDeleted)
SELECT @Id,@TenantId,@Number,r.AgencyBillReceivableId,r.PolicyId,SYSUTCDATETIME(),@RequestedEffectiveDate,r.BalanceAmount,N'PendingReview',@Notes,SYSUTCDATETIME(),@UserId,0 FROM Billing.AgencyBillReceivable r WITH(UPDLOCK,HOLDLOCK) WHERE r.TenantId=@TenantId AND r.AgencyBillReceivableId=@ReceivableId AND r.IsDeleted=0 AND r.BillingTypeCode=N'AgencyBill' AND r.BalanceAmount>0 AND r.DueDate<CONVERT(date,SYSUTCDATETIME()) AND r.PolicyId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Billing.NonPaymentCancellationReferral x WITH(UPDLOCK,HOLDLOCK) WHERE x.TenantId=r.TenantId AND x.AgencyBillReceivableId=r.AgencyBillReceivableId AND x.StatusCode IN(N'PendingReview',N'Approved') AND x.IsDeleted=0);
IF @@ROWCOUNT<>1 THROW 51000,N'Past-due receivable is not eligible or already has an active referral.',1;
INSERT Billing.AgencyBillAuditEvent(AgencyBillAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,ActorUserId,CreatedDateUtc) VALUES(NEWID(),@TenantId,N'NonPaymentReferral',@Id,N'Created',N'Non-payment referral submitted for human review.',@UserId,SYSUTCDATETIME()); COMMIT; SELECT @Id;
""", new { request.TenantId, ReceivableId = request.AgencyBillReceivableId, request.RequestedEffectiveDate, request.Notes, request.UserId }, cancellationToken);

    public async Task ReviewNonPaymentReferralAsync(ReviewNonPaymentReferralRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = """
SET XACT_ABORT ON; BEGIN TRAN;
IF NOT EXISTS(SELECT 1 FROM Billing.AgencyBillOption WHERE TenantId=@TenantId AND OptionGroupCode=N'ReferralDecision' AND OptionCode=@DecisionCode AND IsActive=1 AND IsDeleted=0) THROW 51000,N'Select a configured referral decision.',1;
IF @DecisionCode=N'Approved' AND NOT EXISTS(SELECT 1 FROM Billing.NonPaymentCancellationReferral f JOIN Billing.AgencyBillReceivable r WITH(UPDLOCK,HOLDLOCK) ON r.TenantId=f.TenantId AND r.AgencyBillReceivableId=f.AgencyBillReceivableId WHERE f.TenantId=@TenantId AND f.NonPaymentCancellationReferralId=@Id AND r.IsDeleted=0 AND r.BillingTypeCode=N'AgencyBill' AND r.BalanceAmount>0 AND r.DueDate<CONVERT(date,SYSUTCDATETIME())) THROW 51000,N'Approval requires an outstanding past-due agency-bill obligation.',1;
UPDATE Billing.NonPaymentCancellationReferral SET StatusCode=@DecisionCode,ReviewNotes=@ReviewNotes,ReviewedDateUtc=SYSUTCDATETIME(),ReviewedByUserId=@UserId,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND NonPaymentCancellationReferralId=@Id AND StatusCode=N'PendingReview' AND IsDeleted=0; IF @@ROWCOUNT<>1 THROW 51000,N'Pending referral not found.',1;
INSERT Billing.AgencyBillAuditEvent(AgencyBillAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,NewValueJson,ActorUserId,CreatedDateUtc) VALUES(NEWID(),@TenantId,N'NonPaymentReferral',@Id,N'Reviewed',N'Non-payment referral reviewed; policy cancellation remains a separate authorized workflow.',JSON_OBJECT(N'Decision':@DecisionCode,N'Notes':@ReviewNotes),@UserId,SYSUTCDATETIME()); COMMIT;
""";
        await ExecuteAsync(sql, new { request.TenantId, Id = request.NonPaymentCancellationReferralId, request.DecisionCode, request.ReviewNotes, request.UserId }, cancellationToken);
    }

    public Task<Guid> CreateReconciliationAsync(CreateAgencyBillReconciliationRequest request, CancellationToken cancellationToken = default)
        => ExecuteGuidAsync("""
SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN; DECLARE @Id UNIQUEIDENTIFIER;
SELECT @Id=AgencyBillReconciliationId FROM Billing.AgencyBillReconciliation WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND StatementReference=@StatementReference AND StatementDate=@StatementDate AND IsDeleted=0;
IF @@ROWCOUNT>1 THROW 51000,N'Duplicate statements exist for this reference and date; review existing records.',1;
IF @Id IS NOT NULL
BEGIN
    IF NOT EXISTS(SELECT 1 FROM Billing.AgencyBillReconciliation WHERE TenantId=@TenantId AND AgencyBillReconciliationId=@Id AND StatementAmount=@StatementAmount AND (PeriodStartDate=@PeriodStartDate OR (PeriodStartDate IS NULL AND @PeriodStartDate IS NULL)) AND (PeriodEndDate=@PeriodEndDate OR (PeriodEndDate IS NULL AND @PeriodEndDate IS NULL))) THROW 51000,N'Statement reference and date already exist with different details.',1;
    COMMIT; SELECT @Id; RETURN;
END;
SET @Id=NEWID();
INSERT Billing.AgencyBillReconciliation(AgencyBillReconciliationId,TenantId,ReconciliationNumber,StatementReference,StatementDate,PeriodStartDate,PeriodEndDate,StatementAmount,SubledgerAmount,StatusCode,CreatedDateUtc,CreatedByUserId,IsDeleted) VALUES(@Id,@TenantId,CONCAT(N'ABREC-',REPLACE(CONVERT(NVARCHAR(36),@Id),N'-',N'')),@StatementReference,@StatementDate,@PeriodStartDate,@PeriodEndDate,@StatementAmount,0,N'Draft',SYSUTCDATETIME(),@UserId,0);
INSERT Billing.AgencyBillAuditEvent(AgencyBillAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,ActorUserId,CreatedDateUtc) VALUES(NEWID(),@TenantId,N'Reconciliation',@Id,N'Created',N'Agency-bill reconciliation created.',@UserId,SYSUTCDATETIME()); COMMIT; SELECT @Id;
""", request, cancellationToken);

    public Task<Guid> AddReconciliationLineAsync(AddAgencyBillReconciliationLineRequest request, CancellationToken cancellationToken = default)
        => ExecuteGuidAsync("""
SET XACT_ABORT ON; BEGIN TRAN;
DECLARE @Id UNIQUEIDENTIFIER=NEWID(),@LedgerAmount DECIMAL(18,2),@SourceReceivableId UNIQUEIDENTIFIER,@Currency NVARCHAR(3),@SourceDate DATE,@From DATE,@Through DATE;
SELECT @From=PeriodStartDate,@Through=PeriodEndDate FROM Billing.AgencyBillReconciliation WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AgencyBillReconciliationId=@AgencyBillReconciliationId AND StatusCode IN(N'Draft',N'InProgress') AND IsDeleted=0;
IF @@ROWCOUNT<>1 THROW 51000,N'Open reconciliation not found.',1;
IF @PaymentAllocationId IS NOT NULL
    SELECT @LedgerAmount=CASE WHEN a.StatusCode=N'Reversed' THEN -a.AllocationAmount ELSE a.AllocationAmount END,@SourceReceivableId=r.AgencyBillReceivableId,@Currency=r.CurrencyCode,@SourceDate=CONVERT(date,a.AllocationDateUtc)
    FROM Billing.AgencyBillPaymentAllocation a WITH(UPDLOCK,HOLDLOCK) JOIN Billing.AgencyBillReceivable r ON r.TenantId=a.TenantId AND r.AgencyBillReceivableId=a.AgencyBillReceivableId AND r.IsDeleted=0
    WHERE a.TenantId=@TenantId AND a.AgencyBillPaymentAllocationId=@PaymentAllocationId AND a.IsDeleted=0 AND (@AgencyBillReceivableId IS NULL OR r.AgencyBillReceivableId=@AgencyBillReceivableId);
ELSE
    SELECT @LedgerAmount=BalanceAmount,@SourceReceivableId=AgencyBillReceivableId,@Currency=CurrencyCode,@SourceDate=TransactionDate FROM Billing.AgencyBillReceivable WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AgencyBillReceivableId=@AgencyBillReceivableId AND IsDeleted=0;
IF @LedgerAmount IS NULL THROW 52625,N'A valid tenant-scoped receivable or allocation is required.',1;
IF (@From IS NOT NULL AND @SourceDate<@From) OR (@Through IS NOT NULL AND @SourceDate>@Through) THROW 52626,N'The source is outside the statement period.',1;
IF EXISTS(SELECT 1 FROM Billing.AgencyBillReconciliationLine l WHERE l.TenantId=@TenantId AND l.AgencyBillReconciliationId=@AgencyBillReconciliationId AND l.IsDeleted=0 AND ((@PaymentAllocationId IS NOT NULL AND l.PaymentAllocationId=@PaymentAllocationId) OR (@PaymentAllocationId IS NULL AND l.PaymentAllocationId IS NULL AND l.AgencyBillReceivableId=@SourceReceivableId))) THROW 52627,N'This source is already included in the reconciliation.',1;
IF EXISTS(SELECT 1 FROM Billing.AgencyBillReconciliationLine l JOIN Billing.AgencyBillReceivable r ON r.TenantId=l.TenantId AND r.AgencyBillReceivableId=l.AgencyBillReceivableId WHERE l.TenantId=@TenantId AND l.AgencyBillReconciliationId=@AgencyBillReconciliationId AND l.IsDeleted=0 AND r.CurrencyCode<>@Currency) THROW 52628,N'A reconciliation cannot mix currencies.',1;
IF EXISTS(SELECT 1 FROM Billing.AgencyBillReconciliationLine l WHERE l.TenantId=@TenantId AND l.AgencyBillReconciliationId=@AgencyBillReconciliationId AND l.IsDeleted=0 AND ((l.PaymentAllocationId IS NULL AND @PaymentAllocationId IS NOT NULL) OR (l.PaymentAllocationId IS NOT NULL AND @PaymentAllocationId IS NULL))) THROW 52629,N'Reconcile receivable balances and cash allocations separately.',1;
INSERT Billing.AgencyBillReconciliationLine(AgencyBillReconciliationLineId,TenantId,AgencyBillReconciliationId,AgencyBillReceivableId,PaymentAllocationId,StatementLineReference,StatementAmount,SubledgerAmount,MatchStatusCode,ExceptionReason,CreatedDateUtc,CreatedByUserId,IsDeleted) VALUES(@Id,@TenantId,@AgencyBillReconciliationId,@SourceReceivableId,@PaymentAllocationId,@StatementLineReference,@StatementAmount,@LedgerAmount,CASE WHEN @StatementAmount=@LedgerAmount THEN N'Matched' ELSE N'Exception' END,@ExceptionReason,SYSUTCDATETIME(),@UserId,0);
UPDATE r SET SubledgerAmount=(SELECT COALESCE(SUM(SubledgerAmount),0) FROM Billing.AgencyBillReconciliationLine WHERE TenantId=@TenantId AND AgencyBillReconciliationId=@AgencyBillReconciliationId AND IsDeleted=0),StatusCode=N'InProgress',ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId FROM Billing.AgencyBillReconciliation r WHERE r.TenantId=@TenantId AND r.AgencyBillReconciliationId=@AgencyBillReconciliationId;
INSERT Billing.AgencyBillAuditEvent(AgencyBillAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,ActorUserId,CreatedDateUtc) VALUES(NEWID(),@TenantId,N'Reconciliation',@AgencyBillReconciliationId,N'LineAdded',N'Statement line compared with authoritative subledger amount.',@UserId,SYSUTCDATETIME());
COMMIT; SELECT @Id;
""", request, cancellationToken);

    public async Task UpdateReconciliationLineAsync(UpdateAgencyBillReconciliationLineRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = """
SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN;
DECLARE @Header uniqueidentifier,@Ledger decimal(18,2),@OldStatement decimal(18,2),@OldLedger decimal(18,2),@Tolerance decimal(18,2);
SELECT @Header=l.AgencyBillReconciliationId FROM Billing.AgencyBillReconciliationLine l WHERE l.TenantId=@TenantId AND l.AgencyBillReconciliationLineId=@AgencyBillReconciliationLineId AND l.IsDeleted=0;
IF NOT EXISTS(SELECT 1 FROM Billing.AgencyBillReconciliation WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AgencyBillReconciliationId=@Header AND IsDeleted=0 AND StatusCode IN(N'Draft',N'InProgress')) THROW 51000,N'Only an open statement line can be corrected.',1;
SELECT @Ledger=CASE WHEN l.PaymentAllocationId IS NULL THEN r.BalanceAmount WHEN a.StatusCode=N'Reversed' THEN -a.AllocationAmount ELSE a.AllocationAmount END,@OldStatement=l.StatementAmount,@OldLedger=l.SubledgerAmount FROM Billing.AgencyBillReconciliationLine l WITH(UPDLOCK,HOLDLOCK) JOIN Billing.AgencyBillReceivable r WITH(UPDLOCK,HOLDLOCK) ON r.TenantId=l.TenantId AND r.AgencyBillReceivableId=l.AgencyBillReceivableId AND r.IsDeleted=0 LEFT JOIN Billing.AgencyBillPaymentAllocation a WITH(UPDLOCK,HOLDLOCK) ON a.TenantId=l.TenantId AND a.AgencyBillPaymentAllocationId=l.PaymentAllocationId AND a.AgencyBillReceivableId=r.AgencyBillReceivableId AND a.IsDeleted=0 WHERE l.TenantId=@TenantId AND l.AgencyBillReconciliationLineId=@AgencyBillReconciliationLineId AND l.IsDeleted=0 AND (l.PaymentAllocationId IS NULL OR a.AgencyBillPaymentAllocationId IS NOT NULL);
IF @Ledger IS NULL THROW 51000,N'The statement source is missing or no longer valid.',1;
SELECT @Tolerance=NumericValue FROM Billing.AgencyBillOption WHERE TenantId=@TenantId AND OptionGroupCode=N'Reconciliation' AND OptionCode=N'VarianceTolerance' AND NumericValue>=0 AND NumericValue=ROUND(NumericValue,2) AND IsActive=1 AND IsDeleted=0;
IF @Tolerance IS NULL THROW 51000,N'Configure a valid reconciliation variance tolerance.',1;
UPDATE Billing.AgencyBillReconciliationLine SET StatementAmount=@StatementAmount,SubledgerAmount=@Ledger,MatchStatusCode=CASE WHEN ABS(@StatementAmount-@Ledger)<=@Tolerance THEN N'Matched' ELSE N'Exception' END,ExceptionReason=@Reason,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND AgencyBillReconciliationLineId=@AgencyBillReconciliationLineId;
UPDATE Billing.AgencyBillReconciliation SET SubledgerAmount=(SELECT SUM(SubledgerAmount) FROM Billing.AgencyBillReconciliationLine WHERE TenantId=@TenantId AND AgencyBillReconciliationId=@Header AND IsDeleted=0),ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND AgencyBillReconciliationId=@Header;
INSERT Billing.AgencyBillAuditEvent(AgencyBillAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,OldValueJson,NewValueJson,ActorUserId,CreatedDateUtc) VALUES(NEWID(),@TenantId,N'ReconciliationLine',@AgencyBillReconciliationLineId,N'Corrected',@Reason,JSON_OBJECT(N'StatementAmount':@OldStatement,N'SubledgerAmount':@OldLedger),JSON_OBJECT(N'StatementAmount':@StatementAmount,N'SubledgerAmount':@Ledger),@UserId,SYSUTCDATETIME()); COMMIT;
""";
        await ExecuteAsync(sql, request, cancellationToken);
    }

    public async Task CompleteReconciliationAsync(CompleteAgencyBillReconciliationRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = """
SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN;
DECLARE @Variance DECIMAL(18,2),@Statement DECIMAL(18,2),@LineStatement DECIMAL(18,2),@Ledger DECIMAL(18,2),@Count INT,@Tolerance DECIMAL(18,2);
SELECT @Tolerance=NumericValue FROM Billing.AgencyBillOption WHERE TenantId=@TenantId AND OptionGroupCode=N'Reconciliation' AND OptionCode=N'VarianceTolerance' AND NumericValue>=0 AND NumericValue=ROUND(NumericValue,2) AND IsActive=1 AND IsDeleted=0;
IF @Tolerance IS NULL THROW 51000,N'Configure a valid reconciliation variance tolerance.',1;
IF EXISTS(SELECT 1 FROM Billing.AgencyBillReconciliation WHERE TenantId=@TenantId AND AgencyBillReconciliationId=@Id AND IsDeleted=0 AND StatusCode=N'Completed') BEGIN COMMIT; RETURN; END;
SELECT @Statement=StatementAmount FROM Billing.AgencyBillReconciliation WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AgencyBillReconciliationId=@Id AND StatusCode IN(N'Draft',N'InProgress') AND IsDeleted=0;
IF @Statement IS NULL THROW 51000,N'Open reconciliation not found.',1;
SELECT @LineStatement=SUM(StatementAmount),@Ledger=SUM(SubledgerAmount),@Count=COUNT(*) FROM Billing.AgencyBillReconciliationLine WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AgencyBillReconciliationId=@Id AND IsDeleted=0;
IF @Count=0 OR @LineStatement<>@Statement THROW 52630,N'Statement lines must exist and total the statement header amount.',1;
SET @Variance=@Statement-@Ledger;
IF ABS(@Variance)>@Tolerance THROW 51000,N'Reconciliation variance exceeds configured tolerance.',1;
IF EXISTS(SELECT 1 FROM Billing.AgencyBillReconciliationLine l LEFT JOIN Billing.AgencyBillReceivable r WITH(UPDLOCK,HOLDLOCK) ON r.TenantId=l.TenantId AND r.AgencyBillReceivableId=l.AgencyBillReceivableId AND r.IsDeleted=0 LEFT JOIN Billing.AgencyBillPaymentAllocation a WITH(UPDLOCK,HOLDLOCK) ON a.TenantId=l.TenantId AND a.AgencyBillPaymentAllocationId=l.PaymentAllocationId AND a.AgencyBillReceivableId=l.AgencyBillReceivableId AND a.IsDeleted=0 WHERE l.TenantId=@TenantId AND l.AgencyBillReconciliationId=@Id AND l.IsDeleted=0 AND (r.AgencyBillReceivableId IS NULL OR (l.PaymentAllocationId IS NOT NULL AND a.AgencyBillPaymentAllocationId IS NULL) OR l.SubledgerAmount<>CASE WHEN l.PaymentAllocationId IS NULL THEN r.BalanceAmount WHEN a.StatusCode=N'Reversed' THEN -a.AllocationAmount ELSE a.AllocationAmount END)) THROW 51000,N'Subledger sources changed. Review and refresh the affected statement lines before completion.',1;
IF EXISTS(SELECT 1 FROM Billing.AgencyBillReconciliationLine WHERE TenantId=@TenantId AND AgencyBillReconciliationId=@Id AND ABS(VarianceAmount)>@Tolerance AND IsDeleted=0) THROW 51000,N'Reconciliation has unresolved exception lines.',1;
UPDATE Billing.AgencyBillReconciliationLine SET MatchStatusCode=N'Matched',ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND AgencyBillReconciliationId=@Id AND IsDeleted=0;
UPDATE Billing.AgencyBillReconciliation SET SubledgerAmount=@Ledger,StatusCode=N'Completed',CompletedDateUtc=SYSUTCDATETIME(),ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND AgencyBillReconciliationId=@Id;
INSERT Billing.AgencyBillAuditEvent(AgencyBillAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,NewValueJson,ActorUserId,CreatedDateUtc) VALUES(NEWID(),@TenantId,N'Reconciliation',@Id,N'Completed',N'Agency-bill reconciliation completed.',JSON_OBJECT(N'Variance':@Variance,N'Tolerance':@Tolerance),@UserId,SYSUTCDATETIME()); COMMIT;
""";
        await ExecuteAsync(sql, new { request.TenantId, Id = request.AgencyBillReconciliationId, request.UserId }, cancellationToken);
    }

    public Task<Guid> UpsertFinanceCompanyAsync(UpsertFinanceCompanyRequest request, CancellationToken cancellationToken = default)
        => ExecuteGuidAsync("""SET XACT_ABORT ON; BEGIN TRAN; DECLARE @Id UNIQUEIDENTIFIER=COALESCE(@FinanceCompanyId,NEWID()); IF EXISTS(SELECT 1 FROM Billing.FinanceCompany WHERE TenantId=@TenantId AND FinanceCompanyId=@Id AND IsDeleted=0) UPDATE Billing.FinanceCompany SET CompanyCode=@CompanyCode,CompanyName=@CompanyName,ContactName=@ContactName,EmailAddress=@EmailAddress,PhoneNumber=@PhoneNumber,RemittanceInstructions=@RemittanceInstructions,IsActive=@IsActive,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND FinanceCompanyId=@Id; ELSE INSERT Billing.FinanceCompany(FinanceCompanyId,TenantId,CompanyCode,CompanyName,ContactName,EmailAddress,PhoneNumber,RemittanceInstructions,IsActive,CreatedDateUtc,CreatedByUserId,IsDeleted) VALUES(@Id,@TenantId,@CompanyCode,@CompanyName,@ContactName,@EmailAddress,@PhoneNumber,@RemittanceInstructions,@IsActive,SYSUTCDATETIME(),@UserId,0); INSERT Billing.AgencyBillAuditEvent(AgencyBillAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,ActorUserId,CreatedDateUtc) VALUES(NEWID(),@TenantId,N'FinanceCompany',@Id,N'Upserted',N'Finance company configuration saved.',@UserId,SYSUTCDATETIME()); COMMIT; SELECT @Id;""", request, cancellationToken);

    public Task<Guid> CreateFinanceAgreementAsync(CreateFinanceAgreementRequest request, CancellationToken cancellationToken = default)
        => ExecuteGuidAsync("""
SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRAN; DECLARE @Id UNIQUEIDENTIFIER=NEWID();
IF EXISTS(SELECT 1 FROM Billing.FinanceAgreement WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AgencyBillReceivableId=@AgencyBillReceivableId AND StatusCode=N'Active' AND IsDeleted=0) THROW 51000,N'The receivable already has an active finance agreement.',1;
INSERT Billing.FinanceAgreement(FinanceAgreementId,TenantId,AgencyBillReceivableId,FinanceCompanyId,AgreementNumber,FinancedAmount,DownPaymentAmount,FundingStatusCode,ExpectedFundingDate,CancellationProtectionDate,StatusCode,CreatedDateUtc,CreatedByUserId,IsDeleted) SELECT @Id,@TenantId,r.AgencyBillReceivableId,c.FinanceCompanyId,@AgreementNumber,@FinancedAmount,@DownPaymentAmount,N'Pending',@ExpectedFundingDate,@CancellationProtectionDate,N'Active',SYSUTCDATETIME(),@UserId,0 FROM Billing.AgencyBillReceivable r WITH(UPDLOCK,HOLDLOCK) JOIN Billing.FinanceCompany c ON c.TenantId=r.TenantId AND c.FinanceCompanyId=@FinanceCompanyId AND c.IsActive=1 AND c.IsDeleted=0 WHERE r.TenantId=@TenantId AND r.AgencyBillReceivableId=@AgencyBillReceivableId AND r.IsDeleted=0 AND r.BillingTypeCode=N'AgencyBill' AND r.BalanceAmount>0 AND @FinancedAmount>0 AND @DownPaymentAmount>=0 AND @FinancedAmount<=r.BalanceAmount AND @FinancedAmount+@DownPaymentAmount<=r.OriginalAmount+r.AdjustedAmount;
IF @@ROWCOUNT<>1 THROW 51000,N'Active finance company and agency-bill obligation with sufficient balance are required.',1;
UPDATE Billing.AgencyBillReceivable SET FinanceCompanyId=@FinanceCompanyId,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND AgencyBillReceivableId=@AgencyBillReceivableId AND IsDeleted=0;
INSERT Billing.AgencyBillAuditEvent(AgencyBillAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,ActorUserId,CreatedDateUtc) VALUES(NEWID(),@TenantId,N'FinanceAgreement',@Id,N'Created',N'Premium finance agreement created; no cash receipt was posted.',@UserId,SYSUTCDATETIME()); COMMIT; SELECT @Id;
""", request, cancellationToken);

    public async Task UpdateFinanceAgreementFundingAsync(UpdateFinanceAgreementFundingRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = """
SET XACT_ABORT ON; BEGIN TRAN;
IF NOT EXISTS(SELECT 1 FROM Billing.AgencyBillOption WHERE TenantId=@TenantId AND OptionGroupCode=N'FinanceFundingStatus' AND OptionCode=@FundingStatusCode AND IsActive=1 AND IsDeleted=0) THROW 51000,N'Select a configured finance funding status.',1;
IF (@FundingStatusCode=N'Funded' AND (@FundedDate IS NULL OR @FundedDate>CONVERT(date,SYSUTCDATETIME()) OR NULLIF(LTRIM(RTRIM(@Notes)),N'') IS NULL)) OR (@FundingStatusCode<>N'Funded' AND @FundedDate IS NOT NULL) THROW 51000,N'Confirmed funding requires a valid funding date and evidence notes; other states cannot have a funded date.',1;
UPDATE Billing.FinanceAgreement SET FundingStatusCode=@FundingStatusCode,FundedDate=@FundedDate,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND FinanceAgreementId=@Id AND IsDeleted=0 AND StatusCode=N'Active' AND (FundingStatusCode=@FundingStatusCode OR FundingStatusCode=N'Pending'); IF @@ROWCOUNT<>1 THROW 51000,N'Active pending finance agreement not found or transition is not permitted.',1;
INSERT Billing.AgencyBillAuditEvent(AgencyBillAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,NewValueJson,ActorUserId,CreatedDateUtc) VALUES(NEWID(),@TenantId,N'FinanceAgreement',@Id,N'FundingUpdated',N'Funding evidence updated; cash must be recorded and allocated separately.',JSON_OBJECT(N'Status':@FundingStatusCode,N'FundedDate':@FundedDate,N'Notes':@Notes),@UserId,SYSUTCDATETIME()); COMMIT;
""";
        await ExecuteAsync(sql, new { request.TenantId, Id = request.FinanceAgreementId, request.FundingStatusCode, request.FundedDate, request.Notes, request.UserId }, cancellationToken);
    }

    private async Task<decimal> GetReceivableBalanceAsync(Guid tenantId, Guid receivableId, CancellationToken cancellationToken)
    {
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var balance = await cn.QuerySingleOrDefaultAsync<decimal?>(new CommandDefinition("SELECT BalanceAmount FROM Billing.AgencyBillReceivable WHERE TenantId=@TenantId AND AgencyBillReceivableId=@Id AND IsDeleted=0 AND BalanceAmount>0;", new { TenantId = tenantId, Id = receivableId }, cancellationToken: cancellationToken));
        return balance ?? throw new InvalidOperationException("Open agency-bill receivable not found.");
    }

    private async Task<IReadOnlyList<AgencyBillInstallmentDto>> GetInstallmentsAsync(Guid tenantId, Guid receivableId, CancellationToken cancellationToken)
    {
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return (await cn.QueryAsync<AgencyBillInstallmentDto>(new CommandDefinition("SELECT AgencyBillInstallmentId,TenantId,AgencyBillReceivableId,InstallmentNumber,DueDate,InstallmentAmount,AllocatedAmount,BalanceAmount,StatusCode,GraceDate FROM Billing.AgencyBillInstallment WHERE TenantId=@TenantId AND AgencyBillReceivableId=@Id AND IsDeleted=0 ORDER BY InstallmentNumber;", new { TenantId = tenantId, Id = receivableId }, cancellationToken: cancellationToken))).AsList();
    }

    private async Task<Guid> ExecuteGuidAsync(string sql, object parameters, CancellationToken cancellationToken)
    {
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleAsync<Guid>(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken));
    }

    private async Task ExecuteAsync(string sql, object parameters, CancellationToken cancellationToken)
    {
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken));
    }

    private static Task AuditAsync(IDbConnection connection, IDbTransaction transaction, Guid tenantId, string entityType, Guid entityId, string eventType, string description, Guid? userId, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition("INSERT Billing.AgencyBillAuditEvent(AgencyBillAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,ActorUserId,CreatedDateUtc) VALUES(NEWID(),@TenantId,@EntityType,@EntityId,@EventType,@Description,@UserId,SYSUTCDATETIME());", new { TenantId = tenantId, EntityType = entityType, EntityId = entityId, EventType = eventType, Description = description, UserId = userId }, transaction, cancellationToken: cancellationToken));

    private const string AllocationSql = """
SET XACT_ABORT ON; BEGIN TRAN; DECLARE @Id UNIQUEIDENTIFIER=NEWID(),@PaymentAvailable DECIMAL(18,2),@ReceivableBalance DECIMAL(18,2),@InstallmentBalance DECIMAL(18,2),@PolicyId UNIQUEIDENTIFIER,@PolicyTermId UNIQUEIDENTIFIER,@CashAccount UNIQUEIDENTIFIER,@ArAccount UNIQUEIDENTIFIER,@JournalEntryId UNIQUEIDENTIFIER=NEWID();
IF @IdempotencyKey IS NOT NULL AND EXISTS(SELECT 1 FROM Billing.AgencyBillPaymentAllocation WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND IdempotencyKey=@IdempotencyKey)
BEGIN
    IF NOT EXISTS(SELECT 1 FROM Billing.AgencyBillPaymentAllocation WHERE TenantId=@TenantId AND IdempotencyKey=@IdempotencyKey AND PaymentId=@PaymentId AND AgencyBillReceivableId=@ReceivableId AND (AgencyBillInstallmentId=@InstallmentId OR (AgencyBillInstallmentId IS NULL AND @InstallmentId IS NULL)) AND AllocationAmount=@AllocationAmount AND StatusCode=N'Applied' AND IsDeleted=0)
        THROW 52622,N'Idempotency key was already used for a different allocation.',1;
    SELECT @Id=AgencyBillPaymentAllocationId FROM Billing.AgencyBillPaymentAllocation WHERE TenantId=@TenantId AND IdempotencyKey=@IdempotencyKey;
    COMMIT; SELECT @Id; RETURN;
END;
SELECT @PaymentAvailable=p.Amount-COALESCE((SELECT SUM(CASE WHEN a.StatusCode=N'Applied' THEN a.AllocationAmount ELSE -a.AllocationAmount END) FROM Billing.AgencyBillPaymentAllocation a WHERE a.TenantId=p.TenantId AND a.PaymentId=p.PaymentId AND a.IsDeleted=0),0)-COALESCE((SELECT SUM(pa.AppliedAmount) FROM Billing.PaymentApplication pa WHERE pa.PaymentId=p.PaymentId),0) FROM Billing.Payment p WITH(UPDLOCK,HOLDLOCK) WHERE p.TenantId=@TenantId AND p.PaymentId=@PaymentId AND p.IsDeleted=0;
SELECT @ReceivableBalance=BalanceAmount,@PolicyId=PolicyId,@PolicyTermId=PolicyTermId FROM Billing.AgencyBillReceivable WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AgencyBillReceivableId=@ReceivableId AND BillingTypeCode=N'AgencyBill' AND IsDeleted=0;
IF @InstallmentId IS NOT NULL SELECT @InstallmentBalance=BalanceAmount FROM Billing.AgencyBillInstallment WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AgencyBillInstallmentId=@InstallmentId AND AgencyBillReceivableId=@ReceivableId AND IsDeleted=0;
IF @PaymentAvailable IS NULL OR @ReceivableBalance IS NULL OR @AllocationAmount<=0 OR @AllocationAmount>@PaymentAvailable OR @AllocationAmount>@ReceivableBalance OR (@InstallmentId IS NOT NULL AND (@InstallmentBalance IS NULL OR @AllocationAmount>@InstallmentBalance)) THROW 51000,N'Allocation exceeds available payment, receivable, or installment balance.',1;
IF @InstallmentId IS NULL AND EXISTS(SELECT 1 FROM Billing.AgencyBillInstallment WHERE TenantId=@TenantId AND AgencyBillReceivableId=@ReceivableId AND IsDeleted=0)
    THROW 52623,N'Select an installment so the schedule and receivable remain balanced.',1;
IF NOT EXISTS(SELECT 1 FROM Billing.Payment p JOIN Billing.AgencyBillReceivable r ON r.TenantId=p.TenantId AND r.AccountId=p.AccountId AND r.CurrencyCode=p.CurrencyCode WHERE p.TenantId=@TenantId AND p.PaymentId=@PaymentId AND p.StatusCode=N'Applied' AND p.IsDeleted=0 AND r.AgencyBillReceivableId=@ReceivableId AND r.IsDeleted=0)
    THROW 51002,N'Allocate an applied payment for the same tenant, insured account and currency.',1;
IF NOT EXISTS(SELECT 1 FROM Billing.Invoice i WITH(UPDLOCK,HOLDLOCK) JOIN Billing.AgencyBillReceivable r ON r.TenantId=i.TenantId AND r.SourceInvoiceId=i.InvoiceId WHERE r.TenantId=@TenantId AND r.AgencyBillReceivableId=@ReceivableId AND REPLACE(i.BillingTypeCode,N' ',N'')=N'AgencyBill' AND i.IsDeleted=0 AND i.BalanceAmount=r.BalanceAmount AND i.BalanceAmount>=@AllocationAmount)
    THROW 51003,N'Allocation exceeds the linked invoice balance or the invoice is missing.',1;
SELECT @CashAccount=MAX(CASE WHEN o.OptionCode=N'PremiumTrustCash' THEN a.ChartOfAccountId END),@ArAccount=MAX(CASE WHEN o.OptionCode=N'AccountsReceivable' THEN a.ChartOfAccountId END) FROM Accounting.PolicyAccountingOption o JOIN Finance.ChartOfAccount a ON a.TenantId=o.TenantId AND a.AccountCode=o.TextValue AND a.IsDeleted=0 AND a.IsActive=1 AND a.IsPostable=1 WHERE o.TenantId=@TenantId AND o.OptionGroupCode=N'GLAccount' AND o.IsActive=1 AND o.IsDeleted=0;
IF @CashAccount IS NULL OR @ArAccount IS NULL THROW 51001,N'Required payment allocation GL account mapping is missing.',1;
DECLARE @TrustAccount nvarchar(50);
SELECT @TrustAccount=OptionCode FROM Billing.AgencyBillOption WHERE TenantId=@TenantId AND OptionGroupCode=N'TrustAccount' AND IsDefault=1 AND IsActive=1 AND IsDeleted=0 AND LEN(OptionCode)<=50;
IF @@ROWCOUNT<>1 THROW 51001,N'Configure exactly one default premium trust account.',1;
IF EXISTS(SELECT 1 FROM Finance.AccountingPeriod WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND IsDeleted=0 AND CONVERT(date,SYSUTCDATETIME()) BETWEEN StartDate AND EndDate AND StatusCode IN(N'Closed',N'Locked'))
    THROW 52620,N'Allocation cannot post in a closed or locked accounting period.',1;
INSERT Billing.AgencyBillPaymentAllocation(AgencyBillPaymentAllocationId,TenantId,PaymentId,AgencyBillReceivableId,AgencyBillInstallmentId,AllocationAmount,StatusCode,Notes,CreatedDateUtc,CreatedByUserId,IsDeleted,IdempotencyKey) VALUES(@Id,@TenantId,@PaymentId,@ReceivableId,@InstallmentId,@AllocationAmount,N'Applied',@Notes,SYSUTCDATETIME(),@UserId,0,@IdempotencyKey);
UPDATE Billing.AgencyBillReceivable SET AllocatedAmount=AllocatedAmount+@AllocationAmount,StatusCode=CASE WHEN BalanceAmount-@AllocationAmount<=0 THEN N'Paid' ELSE N'PartiallyPaid' END,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND AgencyBillReceivableId=@ReceivableId;
UPDATE i SET BalanceAmount=i.BalanceAmount-@AllocationAmount,StatusCode=CASE WHEN i.BalanceAmount-@AllocationAmount=0 THEN N'Paid' ELSE N'PartiallyPaid' END,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId FROM Billing.Invoice i JOIN Billing.AgencyBillReceivable r ON r.TenantId=i.TenantId AND r.SourceInvoiceId=i.InvoiceId WHERE r.TenantId=@TenantId AND r.AgencyBillReceivableId=@ReceivableId AND i.IsDeleted=0;
UPDATE s SET OutstandingBalance=COALESCE((SELECT SUM(i.BalanceAmount) FROM Billing.Invoice i WHERE i.TenantId=s.TenantId AND i.PolicyId=s.PolicyId AND i.PolicyTermId=s.PolicyTermId AND i.CurrencyCode=s.CurrencyCode AND i.IsDeleted=0),0),ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId FROM Accounting.PolicyAccountingState s WHERE s.TenantId=@TenantId AND s.PolicyId=@PolicyId AND s.PolicyTermId=@PolicyTermId AND s.IsDeleted=0;
IF @InstallmentId IS NOT NULL UPDATE Billing.AgencyBillInstallment SET AllocatedAmount=AllocatedAmount+@AllocationAmount,StatusCode=CASE WHEN BalanceAmount-@AllocationAmount<=0 THEN N'Paid' ELSE N'PartiallyPaid' END,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND AgencyBillInstallmentId=@InstallmentId;
INSERT Billing.PremiumTrustTransaction(PremiumTrustTransactionId,TenantId,TrustAccountCode,TransactionTypeCode,AgencyBillReceivableId,PaymentId,PaymentAllocationId,TransactionDate,Amount,DirectionCode,StatusCode,CreatedDateUtc,CreatedByUserId,IsDeleted) VALUES(NEWID(),@TenantId,@TrustAccount,N'PremiumReceipt',@ReceivableId,@PaymentId,@Id,CONVERT(date,SYSUTCDATETIME()),@AllocationAmount,N'Credit',N'Posted',SYSUTCDATETIME(),@UserId,0);
INSERT Finance.JournalEntry(JournalEntryId,TenantId,EntryNumber,EntryDate,Description,TotalDebit,TotalCredit,StatusCode,CreatedDateUtc,CreatedByUserId,IsDeleted,PolicyId,PolicyTermId,SourceEventId,EntryTypeCode) VALUES(@JournalEntryId,@TenantId,CONCAT(N'JE-PAY-',RIGHT(REPLACE(CONVERT(NVARCHAR(36),@Id),N'-',N''),12)),CONVERT(date,SYSUTCDATETIME()),N'Agency-bill payment allocation',@AllocationAmount,@AllocationAmount,N'Posted',SYSUTCDATETIME(),@UserId,0,@PolicyId,@PolicyTermId,@Id,N'PaymentAllocation');
INSERT Finance.JournalEntryLine(JournalEntryLineId,JournalEntryId,ChartOfAccountId,DebitAmount,CreditAmount,Memo,[LineNo],TenantId,PolicyId,AccountingCategoryCode) VALUES(NEWID(),@JournalEntryId,@CashAccount,@AllocationAmount,0,N'Premium trust cash received',1,@TenantId,@PolicyId,N'PremiumTrustCash'),(NEWID(),@JournalEntryId,@ArAccount,0,@AllocationAmount,N'Reduce accounts receivable',2,@TenantId,@PolicyId,N'AccountsReceivable');
IF NOT EXISTS(SELECT 1 FROM Billing.AgencyBillReceivable WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND PolicyTermId=@PolicyTermId AND BalanceAmount>0 AND IsDeleted=0)
BEGIN
    UPDATE Accounting.PolicyCommissionSplit SET StatusCode=N'Earned',ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND PolicyTermId=@PolicyTermId AND StatusCode=N'PendingEarned' AND IsDeleted=0;
    UPDATE e SET StatusCode=N'Earned',ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId FROM Commission.CommissionExpectedReceivable e JOIN Accounting.PolicyAccountingState s ON s.TenantId=e.TenantId AND s.PolicyCreatedEventId=e.PolicyCreatedEventId AND s.IsDeleted=0 WHERE e.TenantId=@TenantId AND e.PolicyId=@PolicyId AND s.PolicyTermId=@PolicyTermId AND e.StatusCode=N'Expected' AND e.IsDeleted=0;
END;
INSERT Billing.AgencyBillAuditEvent(AgencyBillAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,NewValueJson,ActorUserId,CreatedDateUtc) VALUES(NEWID(),@TenantId,N'PaymentAllocation',@Id,N'Applied',N'Payment allocated to agency-bill receivable.',JSON_OBJECT(N'Amount':@AllocationAmount,N'PaymentId':@PaymentId,N'ReceivableId':@ReceivableId),@UserId,SYSUTCDATETIME()); COMMIT; SELECT @Id;
""";

    private const string ReversalSql = """
SET XACT_ABORT ON; BEGIN TRAN; DECLARE @Id UNIQUEIDENTIFIER=NEWID(),@PaymentId UNIQUEIDENTIFIER,@ReceivableId UNIQUEIDENTIFIER,@InstallmentId UNIQUEIDENTIFIER,@Amount DECIMAL(18,2),@PolicyId UNIQUEIDENTIFIER,@PolicyTermId UNIQUEIDENTIFIER,@CashAccount UNIQUEIDENTIFIER,@ArAccount UNIQUEIDENTIFIER,@JournalEntryId UNIQUEIDENTIFIER=NEWID();
SELECT @PaymentId=PaymentId,@ReceivableId=AgencyBillReceivableId,@InstallmentId=AgencyBillInstallmentId,@Amount=AllocationAmount FROM Billing.AgencyBillPaymentAllocation WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AgencyBillPaymentAllocationId=@AllocationId AND StatusCode=N'Applied' AND IsDeleted=0; IF @Amount IS NULL THROW 51000,N'Applied allocation not found.',1;
IF EXISTS(SELECT 1 FROM Billing.AgencyBillPaymentAllocation WHERE TenantId=@TenantId AND ReversalOfAllocationId=@AllocationId AND IsDeleted=0) BEGIN COMMIT; SELECT AgencyBillPaymentAllocationId FROM Billing.AgencyBillPaymentAllocation WHERE TenantId=@TenantId AND ReversalOfAllocationId=@AllocationId AND IsDeleted=0; RETURN; END;
SELECT @PolicyId=PolicyId,@PolicyTermId=PolicyTermId FROM Billing.AgencyBillReceivable WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND AgencyBillReceivableId=@ReceivableId AND IsDeleted=0 AND AllocatedAmount>=@Amount;
IF NOT EXISTS(SELECT 1 FROM Billing.AgencyBillReceivable r JOIN Billing.Invoice i WITH(UPDLOCK,HOLDLOCK) ON i.TenantId=r.TenantId AND i.InvoiceId=r.SourceInvoiceId AND i.IsDeleted=0 WHERE r.TenantId=@TenantId AND r.AgencyBillReceivableId=@ReceivableId AND r.IsDeleted=0 AND r.AllocatedAmount>=@Amount AND i.BalanceAmount=r.BalanceAmount)
    THROW 52624,N'Invoice and receivable balances disagree; resolve the accounting exception before reversal.',1;
SELECT @CashAccount=MAX(CASE WHEN l.AccountingCategoryCode=N'PremiumTrustCash' THEN l.ChartOfAccountId END),@ArAccount=MAX(CASE WHEN l.AccountingCategoryCode=N'AccountsReceivable' THEN l.ChartOfAccountId END) FROM Finance.JournalEntry j JOIN Finance.JournalEntryLine l ON l.JournalEntryId=j.JournalEntryId AND l.TenantId=j.TenantId WHERE j.TenantId=@TenantId AND j.SourceEventId=@AllocationId AND j.EntryTypeCode=N'PaymentAllocation' AND j.StatusCode=N'Posted' AND j.IsDeleted=0;
IF @CashAccount IS NULL OR @ArAccount IS NULL THROW 51001,N'Original posted allocation journal is missing. Reverse historical payments through their original payment workflow.',1;
IF (SELECT COUNT(*) FROM Billing.PremiumTrustTransaction WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND PaymentAllocationId=@AllocationId AND AgencyBillReceivableId=@ReceivableId AND PaymentId=@PaymentId AND Amount=@Amount AND DirectionCode=N'Credit' AND StatusCode=N'Posted' AND IsDeleted=0)<>1 THROW 51001,N'Original premium trust receipt is missing or inconsistent; resolve the ledger exception before reversal.',1;
IF EXISTS(SELECT 1 FROM Finance.AccountingPeriod WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND IsDeleted=0 AND CONVERT(date,SYSUTCDATETIME()) BETWEEN StartDate AND EndDate AND StatusCode IN(N'Closed',N'Locked'))
    THROW 52621,N'Allocation reversal cannot post in a closed or locked accounting period.',1;
INSERT Billing.AgencyBillPaymentAllocation(AgencyBillPaymentAllocationId,TenantId,PaymentId,AgencyBillReceivableId,AgencyBillInstallmentId,AllocationAmount,StatusCode,ReversalOfAllocationId,Notes,CreatedDateUtc,CreatedByUserId,IsDeleted) VALUES(@Id,@TenantId,@PaymentId,@ReceivableId,@InstallmentId,@Amount,N'Reversed',@AllocationId,@Reason,SYSUTCDATETIME(),@UserId,0);
UPDATE Billing.AgencyBillReceivable SET AllocatedAmount=AllocatedAmount-@Amount,StatusCode=CASE WHEN BalanceAmount+@Amount<=0 THEN N'Paid' WHEN AllocatedAmount-@Amount>0 THEN N'PartiallyPaid' ELSE N'Open' END,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND AgencyBillReceivableId=@ReceivableId;
UPDATE i SET BalanceAmount=i.BalanceAmount+@Amount,StatusCode=CASE WHEN i.BalanceAmount+@Amount<=0 THEN N'Paid' WHEN i.BalanceAmount+@Amount<i.TotalAmount THEN N'PartiallyPaid' ELSE N'Open' END,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId FROM Billing.Invoice i JOIN Billing.AgencyBillReceivable r ON r.TenantId=i.TenantId AND r.SourceInvoiceId=i.InvoiceId WHERE r.TenantId=@TenantId AND r.AgencyBillReceivableId=@ReceivableId AND i.IsDeleted=0;
UPDATE s SET OutstandingBalance=COALESCE((SELECT SUM(i.BalanceAmount) FROM Billing.Invoice i WHERE i.TenantId=s.TenantId AND i.PolicyId=s.PolicyId AND i.PolicyTermId=s.PolicyTermId AND i.CurrencyCode=s.CurrencyCode AND i.IsDeleted=0),0),ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId FROM Accounting.PolicyAccountingState s WHERE s.TenantId=@TenantId AND s.PolicyId=@PolicyId AND s.PolicyTermId=@PolicyTermId AND s.IsDeleted=0;
IF @InstallmentId IS NOT NULL UPDATE Billing.AgencyBillInstallment SET AllocatedAmount=AllocatedAmount-@Amount,StatusCode=CASE WHEN BalanceAmount+@Amount<=0 THEN N'Paid' WHEN AllocatedAmount-@Amount>0 THEN N'PartiallyPaid' WHEN DueDate<CONVERT(date,SYSUTCDATETIME()) THEN N'PastDue' ELSE N'Scheduled' END,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND AgencyBillInstallmentId=@InstallmentId;
INSERT Billing.PremiumTrustTransaction(PremiumTrustTransactionId,TenantId,TrustAccountCode,TransactionTypeCode,AgencyBillReceivableId,PaymentId,PaymentAllocationId,TransactionDate,Amount,DirectionCode,StatusCode,ReversalOfTransactionId,CreatedDateUtc,CreatedByUserId,IsDeleted) SELECT NEWID(),@TenantId,TrustAccountCode,N'PremiumReceiptReversal',@ReceivableId,@PaymentId,@Id,CONVERT(date,SYSUTCDATETIME()),@Amount,N'Debit',N'Posted',PremiumTrustTransactionId,SYSUTCDATETIME(),@UserId,0 FROM Billing.PremiumTrustTransaction WHERE TenantId=@TenantId AND PaymentAllocationId=@AllocationId AND StatusCode=N'Posted' AND IsDeleted=0;
INSERT Finance.JournalEntry(JournalEntryId,TenantId,EntryNumber,EntryDate,Description,TotalDebit,TotalCredit,StatusCode,CreatedDateUtc,CreatedByUserId,IsDeleted,PolicyId,PolicyTermId,SourceEventId,EntryTypeCode) VALUES(@JournalEntryId,@TenantId,CONCAT(N'JE-REV-',RIGHT(REPLACE(CONVERT(NVARCHAR(36),@Id),N'-',N''),12)),CONVERT(date,SYSUTCDATETIME()),N'Agency-bill payment allocation reversal',@Amount,@Amount,N'Posted',SYSUTCDATETIME(),@UserId,0,@PolicyId,@PolicyTermId,@Id,N'PaymentAllocationReversal');
INSERT Finance.JournalEntryLine(JournalEntryLineId,JournalEntryId,ChartOfAccountId,DebitAmount,CreditAmount,Memo,[LineNo],TenantId,PolicyId,AccountingCategoryCode) VALUES(NEWID(),@JournalEntryId,@ArAccount,@Amount,0,N'Restore accounts receivable',1,@TenantId,@PolicyId,N'AccountsReceivable'),(NEWID(),@JournalEntryId,@CashAccount,0,@Amount,N'Reverse premium trust cash',2,@TenantId,@PolicyId,N'PremiumTrustCash');
UPDATE Accounting.PolicyCommissionSplit SET StatusCode=N'PendingEarned',ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND PolicyTermId=@PolicyTermId AND StatusCode=N'Earned' AND IsDeleted=0;
UPDATE e SET StatusCode=N'Expected',ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId FROM Commission.CommissionExpectedReceivable e JOIN Accounting.PolicyAccountingState s ON s.TenantId=e.TenantId AND s.PolicyCreatedEventId=e.PolicyCreatedEventId AND s.IsDeleted=0 WHERE e.TenantId=@TenantId AND e.PolicyId=@PolicyId AND s.PolicyTermId=@PolicyTermId AND e.StatusCode=N'Earned' AND e.IsDeleted=0;
INSERT Billing.AgencyBillAuditEvent(AgencyBillAuditEventId,TenantId,EntityTypeCode,EntityId,EventTypeCode,EventDescription,NewValueJson,ActorUserId,CreatedDateUtc) VALUES(NEWID(),@TenantId,N'PaymentAllocation',@Id,N'Reversed',N'Payment allocation and trust receipt reversed.',JSON_OBJECT(N'OriginalAllocationId':@AllocationId,N'Amount':@Amount,N'Reason':@Reason),@UserId,SYSUTCDATETIME()); COMMIT; SELECT @Id;
""";
}
