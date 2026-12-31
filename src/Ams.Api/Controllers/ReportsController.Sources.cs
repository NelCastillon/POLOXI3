using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Ams.Api.Security;
using Ams.Application.Common.Dtos;
using Dapper;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

public sealed partial class ReportsController
{
    private bool CanAccess(Guid tenantId, string permission = "REPORT_VIEW")
        => AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
           && AuthenticatedRequestContext.GetGrantedPermissions(User).Any(p => p == "NAV_ALL" || p.Equals(permission, StringComparison.OrdinalIgnoreCase));

    private IActionResult UnsupportedReport() => Problem("This report has no verified data source configured.", statusCode: 501);

    private void SetCapabilities(ReportDefinitionDto report, Guid tenantId)
    {
        var hasSource = report.IsActive && TryGetReportSource(report.ReportCode, out var source) && CanAccess(tenantId, source.Permission);
        report.CanPreview = hasSource && CanAccess(tenantId);
        report.CanExport = hasSource && CanAccess(tenantId, "REPORT_EXPORT");
        report.OutputFormats = hasSource ? "Excel" : string.Empty;
    }

    private sealed record ReportSource(string Permission, string Sql, string[] Fields);

    private static bool TryGetReportSource(string code, [NotNullWhen(true)] out ReportSource? source)
    {
        source = code switch
        {
            "SUBMISSION-ACTIVITY" => new("SUBMISSION_VIEW", """
                SELECT s.SubmissionNumber, s.LineOfBusiness, s.Status AS Stage, s.EffectiveDate,
                    (SELECT COUNT(*) FROM Submissions.SubmissionMarket m WHERE m.TenantId=s.TenantId AND m.SubmissionId=s.SubmissionId AND m.IsDeleted=0) AS MarketCount,
                    (SELECT COUNT(*) FROM Submissions.Quote q WHERE q.SubmissionId=s.SubmissionId AND q.IsDeleted=0) AS QuoteCount
                FROM Submissions.Submission s WHERE s.TenantId=@TenantId AND s.IsDeleted=0
                ORDER BY s.EffectiveDate DESC,s.SubmissionNumber,s.SubmissionId;
                """, ["SubmissionNumber", "LineOfBusiness", "Stage", "EffectiveDate", "MarketCount", "QuoteCount"]),
            "QUOTE-TURNAROUND" => new("SUBMISSION_VIEW", """
                SELECT s.SubmissionNumber, r.RequestVersion, r.StatusCode AS Stage, r.DeliveryMethodCode AS DeliveryMethod,
                    r.RequestedDateUtc AS RequestedDate, r.DispatchedDateUtc AS DispatchedDate, r.DueDateUtc AS DueDate,
                    r.ResponseDateUtc AS ResponseDate, DATEDIFF(day,r.RequestedDateUtc,r.ResponseDateUtc) AS ResponseDays, r.QuoteRequestId AS RequestId
                FROM Submissions.QuoteRequest r
                JOIN Submissions.Submission s ON s.TenantId=r.TenantId AND s.SubmissionId=r.SubmissionId AND s.IsDeleted=0
                WHERE r.TenantId=@TenantId AND r.IsDeleted=0
                ORDER BY r.RequestedDateUtc DESC,r.QuoteRequestId;
                """, ["SubmissionNumber", "RequestVersion", "Stage", "DeliveryMethod", "RequestedDate", "DispatchedDate", "DueDate", "ResponseDate", "ResponseDays", "RequestId"]),
            "BIND-TRACKING" => new("SUBMISSION_VIEW", """
                SELECT s.SubmissionNumber, b.BindStatusCode AS Stage, b.RequestedDateUtc AS RequestedDate,
                    b.SubmittedDateUtc AS SubmittedDate, b.ResponseDueDateUtc AS ResponseDueDate,
                    b.BoundDateUtc AS BoundDate, b.EffectiveDate, b.PolicyBindTransactionId AS TransactionId
                FROM Submissions.PolicyBindTransaction b
                JOIN Submissions.Submission s ON s.TenantId=b.TenantId AND s.SubmissionId=b.SubmissionId AND s.IsDeleted=0
                WHERE b.TenantId=@TenantId AND b.IsDeleted=0
                ORDER BY b.RequestedDateUtc DESC,b.PolicyBindTransactionId;
                """, ["SubmissionNumber", "Stage", "RequestedDate", "SubmittedDate", "ResponseDueDate", "BoundDate", "EffectiveDate", "TransactionId"]),
            "INVOICE-OUTSTANDING" => new("BILLING_VIEW", """
                SELECT i.InvoiceNumber, i.StatusCode AS Stage, i.InvoiceDate, i.DueDate, i.CurrencyCode, i.BalanceAmount AS Balance,
                    CASE WHEN i.DueDate IS NULL THEN NULL WHEN i.DueDate < CONVERT(date,SYSUTCDATETIME())
                        THEN DATEDIFF(day,i.DueDate,SYSUTCDATETIME()) ELSE 0 END AS DaysPastDue
                FROM Billing.Invoice i WHERE i.TenantId=@TenantId AND i.IsDeleted=0 AND i.BalanceAmount>0
                ORDER BY DaysPastDue DESC,i.DueDate,i.InvoiceId;
                """, ["InvoiceNumber", "Stage", "InvoiceDate", "DueDate", "CurrencyCode", "Balance", "DaysPastDue"]),
            "SERVICE-REQUEST-VOLUME" => new("REPORT_VIEW", """
                SELECT RequestTypeCode AS RequestType, StatusCode AS Status, COUNT(1) AS RequestCount
                FROM OPS.ServiceRequest WHERE TenantId = @TenantId AND IsDeleted = 0
                  AND (@TenantId <> @LegacySeedTenant OR RequestNumber NOT IN
                      (N'SR-OPS-0001', N'CSR-SR-1001', N'CSR-END-1001', N'CSR-COI-1001', N'CSR-BIL-1001', N'CSR-CMP-1001', N'CSR-FUP-1001'))
                GROUP BY RequestTypeCode, StatusCode ORDER BY RequestTypeCode, StatusCode;
                """, ["RequestType", "Status", "RequestCount"]),
            "CLAIMS-OPEN" => new("CLAIM_VIEW", """
                SELECT ClaimNumber, PolicyNumber, DateReported AS ReportedDate, Status
                FROM Claims.Claim WHERE TenantId = @TenantId AND IsDeleted = 0 AND Status NOT IN (N'Closed', N'Denied')
                  AND (@TenantId <> @LegacySeedTenant OR ClaimNumber NOT IN
                      (N'CLM-2025-00142', N'CLM-2025-00133', N'CLM-2025-00131', N'CLM-2024-0001', N'CLM-2024-0002', N'CLM-2024-0003', N'CLM-2024-0004', N'CLM-2024-0005'))
                ORDER BY DateReported DESC, ClaimNumber;
                """, ["ClaimNumber", "PolicyNumber", "ReportedDate", "Status"]),
            "FINANCE-AR-AGING" => new("BILLING_VIEW", """
                SELECT InvoiceNumber, DueDate, StatusCode AS Status, BalanceAmount AS Balance, CurrencyCode,
                    CASE WHEN DueDate IS NULL THEN NULL WHEN DueDate >= CONVERT(date, SYSUTCDATETIME()) THEN 0
                         ELSE DATEDIFF(day, DueDate, SYSUTCDATETIME()) END AS DaysPastDue
                FROM Billing.Invoice WHERE TenantId = @TenantId AND IsDeleted = 0 AND BalanceAmount > 0
                  AND InvoiceId NOT IN ('70000000-0000-0000-0000-000000000001', '70000000-0000-0000-0000-000000000002',
                      '70000000-0000-0000-0000-000000000003', '70000000-0000-0000-0000-000000000004')
                ORDER BY DueDate, InvoiceNumber;
                """, ["InvoiceNumber", "DueDate", "Status", "Balance", "CurrencyCode", "DaysPastDue"]),
            "COMMISSION-CARRIER-STATEMENTS" => new("COMMISSION_VIEW", """
                SELECT StatementNumber, StatementDate, PeriodStartDate, PeriodEndDate, CurrencyCode,
                    GrossPremiumAmount, CommissionAmount, ChargebackAmount, NetReceivedAmount,
                    ImportStatusCode AS ImportStatus, ReconciliationStatusCode AS ReconciliationStatus
                FROM Commission.CarrierCommissionStatement
                WHERE TenantId = @TenantId AND IsDeleted = 0
                ORDER BY StatementDate DESC, StatementNumber, CarrierCommissionStatementId;
                """, ["StatementNumber", "StatementDate", "PeriodStartDate", "PeriodEndDate", "CurrencyCode",
                    "GrossPremiumAmount", "CommissionAmount", "ChargebackAmount", "NetReceivedAmount", "ImportStatus", "ReconciliationStatus"]),
            "SALES-PIPELINE" => new("OPPORTUNITY_VIEW", """
                SELECT OpportunityNumber, OpportunityName, ForecastCategoryCode AS ForecastCategory, CloseDate, EstimatedAmount
                FROM CRM.Opportunity WHERE TenantId = @TenantId AND IsDeleted = 0 AND StatusCodeId = 1
                  AND OpportunityId NOT IN ('c2000000-0000-0000-0000-000000000001', 'c2000000-0000-0000-0000-000000000002',
                      'c2000000-0000-0000-0000-000000000003', 'c2000000-0000-0000-0000-000000000004')
                ORDER BY CloseDate, OpportunityNumber;
                """, ["OpportunityNumber", "OpportunityName", "ForecastCategory", "CloseDate", "EstimatedAmount"]),
            "RETENTION-CASE-REGISTER" => new("RENEWAL_VIEW", """
                SELECT bp.PolicyNumber, a.AccountName, rc.LineOfBusiness, pt.ExpirationDate, rc.Stage, rc.OutreachStatus
                FROM Renewal.RetentionCase rc
                INNER JOIN Policy.PolicyTerm pt ON pt.PolicyTermId = rc.SourcePolicyTermId AND pt.PolicyId = rc.PolicyId
                    AND pt.TenantId = rc.TenantId AND pt.IsDeleted = 0
                INNER JOIN Submissions.BoundPolicy bp ON bp.PolicyId = pt.PolicyId AND bp.TenantId = pt.TenantId AND bp.IsDeleted = 0
                INNER JOIN Client.Account a ON a.AccountId = bp.AccountId AND a.TenantId = bp.TenantId AND a.IsDeleted = 0
                WHERE rc.TenantId = @TenantId AND rc.IsDeleted = 0
                  AND rc.RetentionCaseId NOT IN ('f1000000-0000-0000-0000-000000000101', 'f1000000-0000-0000-0000-000000000102',
                      'f1000000-0000-0000-0000-000000000103', 'f1000000-0000-0000-0000-000000000104',
                      'f1000000-0000-0000-0000-000000000105', 'f1000000-0000-0000-0000-000000000106')
                ORDER BY pt.ExpirationDate, bp.PolicyNumber, rc.RetentionCaseId;
                """, ["PolicyNumber", "AccountName", "LineOfBusiness", "ExpirationDate", "Stage", "OutreachStatus"]),
            "POLICY-TERM-REGISTER" => new("POLICY_VIEW", """
                SELECT bp.PolicyNumber, pt.TermNumber, pt.EffectiveDate, pt.ExpirationDate,
                    pt.TermStatusCode AS TermStatus, pt.TransactionTypeCode AS TransactionType, pt.WrittenPremium
                FROM Policy.PolicyTerm pt
                INNER JOIN Submissions.BoundPolicy bp ON bp.PolicyId = pt.PolicyId AND bp.TenantId = pt.TenantId AND bp.IsDeleted = 0
                WHERE pt.TenantId = @TenantId AND pt.IsDeleted = 0
                ORDER BY pt.EffectiveDate DESC, bp.PolicyNumber, pt.TermNumber, pt.PolicyTermId;
                """, ["PolicyNumber", "TermNumber", "EffectiveDate", "ExpirationDate", "TermStatus", "TransactionType", "WrittenPremium"]),
            _ => null
        };
        return source is not null;
    }

    private static async Task<ReportPreviewDto> LoadPreviewAsync(IDbConnection connection, Guid tenantId, ReportDefinitionDto report, ReportSource source, CancellationToken cancellationToken)
    {
        // Older migrations generated IDs for some fixtures; their exact business keys are scoped to the seed tenant.
        var records = await connection.QueryAsync(new CommandDefinition(source.Sql, new { TenantId = tenantId, LegacySeedTenant = new Guid("00000000-0000-0000-0000-000000000001") }, cancellationToken: cancellationToken));
        var rows = records.Cast<IDictionary<string, object>>().Select(record => source.Fields.ToDictionary(field => field, field => record[field] switch
        {
            DateTime date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            IFormattable value => value.ToString(null, CultureInfo.InvariantCulture),
            object value => value.ToString() ?? string.Empty,
            _ => string.Empty
        })).ToList();

        return new ReportPreviewDto
        {
            ReportDefinitionId = report.ReportDefinitionId,
            ReportCode = report.ReportCode,
            ReportName = report.ReportName,
            Description = report.Description,
            ModuleCode = report.ModuleCode,
            ReportTypeCode = report.ReportTypeCode,
            OutputFormats = "Excel",
            GeneratedDateUtc = DateTime.UtcNow,
            RowCount = rows.Count,
            Columns = source.Fields.Select(field => new ReportPreviewColumnDto(field, field, InferDataType(field))).ToList(),
            Rows = rows
        };
    }
}
