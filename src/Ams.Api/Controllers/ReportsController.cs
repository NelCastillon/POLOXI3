using Ams.Application.Abstractions.Services;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Dapper;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Globalization;
using System.Text;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/reports")]
public sealed partial class ReportsController : ControllerBase
{
    private readonly IReportService _service;
    private readonly ISqlConnectionFactory _connectionFactory;

    public ReportsController(IReportService service, ISqlConnectionFactory connectionFactory)
    {
        _service = service;
        _connectionFactory = connectionFactory;
    }

    private async Task EnsureReportDataAsync(Guid? tenantId, CancellationToken cancellationToken)
    {
        const string sql = @"
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'Core') EXEC(N'CREATE SCHEMA Core');

IF OBJECT_ID(N'Core.ReportDefinition', N'U') IS NULL
BEGIN
    CREATE TABLE Core.ReportDefinition
    (
        ReportDefinitionId UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID() PRIMARY KEY,
        TenantId UNIQUEIDENTIFIER NULL,
        ReportCode NVARCHAR(100) NOT NULL,
        ReportName NVARCHAR(250) NOT NULL,
        Description NVARCHAR(1000) NULL,
        ModuleCode NVARCHAR(80) NOT NULL,
        ReportTypeCode NVARCHAR(80) NOT NULL,
        OutputFormats NVARCHAR(200) NOT NULL,
        DefinitionJson NVARCHAR(MAX) NULL,
        IsSystemReport BIT NOT NULL DEFAULT 1,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CreatedByUserId UNIQUEIDENTIFIER NULL,
        ModifiedDateUtc DATETIME2 NULL,
        ModifiedByUserId UNIQUEIDENTIFIER NULL,
        IsDeleted BIT NOT NULL DEFAULT 0
    );
    CREATE UNIQUE INDEX UX_ReportDefinition_Code ON Core.ReportDefinition(ReportCode) WHERE IsDeleted = 0;
END;

IF COL_LENGTH(N'Core.ReportDefinition', N'DefinitionJson') IS NULL
BEGIN
    ALTER TABLE Core.ReportDefinition ADD DefinitionJson NVARCHAR(MAX) NULL;
END;

IF COL_LENGTH(N'Core.ReportDefinition', N'CreatedByUserId') IS NULL
BEGIN
    ALTER TABLE Core.ReportDefinition ADD CreatedByUserId UNIQUEIDENTIFIER NULL;
END;

IF COL_LENGTH(N'Core.ReportDefinition', N'ModifiedByUserId') IS NULL
BEGIN
    ALTER TABLE Core.ReportDefinition ADD ModifiedByUserId UNIQUEIDENTIFIER NULL;
END;

IF OBJECT_ID(N'Core.ReportExecution', N'U') IS NULL
BEGIN
    CREATE TABLE Core.ReportExecution
    (
        ReportExecutionId UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID() PRIMARY KEY,
        TenantId UNIQUEIDENTIFIER NOT NULL,
        ReportDefinitionId UNIQUEIDENTIFIER NOT NULL,
        ReportScheduleId UNIQUEIDENTIFIER NULL,
        StatusCode NVARCHAR(80) NOT NULL,
        OutputFormat NVARCHAR(40) NOT NULL,
        StoragePath NVARCHAR(1000) NULL,
        FileSizeBytes BIGINT NULL,
        [RowCount] INT NULL,
        StartedDateUtc DATETIME2 NULL,
        CompletedDateUtc DATETIME2 NULL,
        ErrorMessage NVARCHAR(2000) NULL,
        RequestedByUserId UNIQUEIDENTIFIER NULL,
        CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CreatedByUserId UNIQUEIDENTIFIER NULL,
        ModifiedDateUtc DATETIME2 NULL,
        ModifiedByUserId UNIQUEIDENTIFIER NULL,
        IsDeleted BIT NOT NULL DEFAULT 0
    );
END;

IF OBJECT_ID(N'Core.ReportSchedule', N'U') IS NULL
BEGIN
    CREATE TABLE Core.ReportSchedule
    (
        ReportScheduleId UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID() PRIMARY KEY,
        TenantId UNIQUEIDENTIFIER NOT NULL,
        ReportDefinitionId UNIQUEIDENTIFIER NOT NULL,
        ScheduleName NVARCHAR(250) NOT NULL,
        FrequencyCode NVARCHAR(80) NOT NULL,
        CronExpression NVARCHAR(120) NULL,
        OutputFormat NVARCHAR(40) NOT NULL,
        DeliveryEmail NVARCHAR(254) NOT NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        NextRunDateUtc DATETIME2 NULL,
        CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CreatedByUserId UNIQUEIDENTIFIER NULL,
        ModifiedDateUtc DATETIME2 NULL,
        ModifiedByUserId UNIQUEIDENTIFIER NULL,
        IsDeleted BIT NOT NULL DEFAULT 0
    );
END;

DECLARE @Reports TABLE (ReportCode NVARCHAR(100), ReportName NVARCHAR(250), Description NVARCHAR(1000), ModuleCode NVARCHAR(80), ReportTypeCode NVARCHAR(80), OutputFormats NVARCHAR(200));
INSERT INTO @Reports VALUES
(N'SUBMISSION-ACTIVITY',N'Submission Activity',N'Compare actual market and quote counts against submission stages and effective dates.',N'Submission',N'Operational',N'Excel'),
(N'QUOTE-TURNAROUND',N'Quote Turnaround',N'Request, dispatch, due and response dates with elapsed calendar days per request version.',N'Submission',N'Operational',N'Excel'),
(N'BIND-TRACKING',N'Bind Tracking',N'Compare requested, submitted and bound dates with carrier response deadlines.',N'Submission',N'Operational',N'Excel'),
(N'INVOICE-OUTSTANDING',N'Outstanding Invoices',N'Positive invoice balances by currency and payment due date, including days past due.',N'Finance',N'Financial',N'Excel'),
(N'AGENCY-EXEC-SUMMARY',N'Agency Executive Summary',N'Tenant-wide production, revenue, retention, service, and operational KPI summary.',N'Agency',N'Dashboard',N'PDF,Excel,CSV'),
(N'AGENCY-BRANCH-PERF',N'Branch Performance Report',N'Premium, revenue, policy count, and conversion performance by branch.',N'Agency',N'Operational',N'PDF,Excel'),
(N'SALES-PIPELINE',N'Sales Pipeline Detail',N'Open opportunities by stage, producer, expected close, and estimated revenue.',N'Sales',N'Detail',N'Excel,CSV'),
(N'SALES-CONVERSION',N'Sales Conversion Funnel',N'Lead-to-account and opportunity conversion metrics by source and producer.',N'Sales',N'Analytics',N'PDF,Excel'),
(N'POLICY-BOOK',N'Policy Book of Business',N'Active policies by line of business, carrier, account type, branch, and producer.',N'Policy',N'Detail',N'Excel,CSV'),
(N'POLICY-CARRIER-MIX',N'Carrier Mix and Premium',N'Premium distribution and policy counts by carrier and line of business.',N'Policy',N'Analytics',N'PDF,Excel'),
(N'RETENTION-EXPIRING',N'Expiring Policies and Retention',N'Renewal pipeline, expiration windows, retention risk, and action status.',N'Retention',N'Operational',N'PDF,Excel,CSV'),
(N'RETENTION-RISK',N'Renewal Risk Scorecard',N'Renewal risk scoring, premium at risk, and producer/CSR follow-up status.',N'Retention',N'Analytics',N'PDF,Excel'),
(N'CLAIMS-OPEN',N'Open Claims Register',N'Open claims by account, policy, carrier, status, reserve, and severity.',N'Claims',N'Detail',N'Excel,CSV'),
(N'CLAIMS-LOSS-RATIO',N'Claims Loss Ratio Summary',N'Loss ratio, claim frequency, severity, and trend analysis by LOB and carrier.',N'Claims',N'Analytics',N'PDF,Excel'),
(N'FINANCE-AR-AGING',N'AR Aging Summary',N'Outstanding receivables by aging bucket, account, producer, and billing status.',N'Finance',N'Financial',N'PDF,Excel,CSV'),
(N'FINANCE-REVENUE',N'Revenue and Billing Performance',N'Revenue, invoice, payment, write-off, and collection performance.',N'Finance',N'Financial',N'PDF,Excel'),
(N'PRODUCER-SCORECARD',N'Producer Scorecard',N'Producer premium, revenue, activity, retention, and commission metrics.',N'Producer',N'Analytics',N'PDF,Excel'),
(N'PRODUCER-COMMISSIONS',N'Commission Statement Summary',N'Commission statement totals, exceptions, adjustments, and payout status.',N'Producer',N'Financial',N'PDF,Excel,CSV'),
(N'MARKETING-CAMPAIGN-ROI',N'Marketing Campaign ROI',N'Campaign reach, engagement, conversion, revenue attribution, and ROAS.',N'Marketing',N'Analytics',N'PDF,Excel'),
(N'MARKETING-LEAD-SOURCES',N'Lead Source Attribution',N'Lead volume, conversion, revenue, and ROI by marketing source.',N'Marketing',N'Analytics',N'Excel,CSV'),
(N'SERVICE-REQUEST-VOLUME',N'Service Request Volume',N'Service request counts by recorded type and status.',N'Service',N'Analytics',N'Excel'),
(N'RETENTION-CASE-REGISTER',N'Renewal Case Register',N'Recorded renewal cases linked to a source policy term and account, with expiration dates, stages, and outreach statuses.',N'Retention',N'Operational',N'Excel'),
(N'POLICY-TERM-REGISTER',N'Policy Term Register',N'Recorded policy terms with effective and expiration dates, term status, transaction type, and written premium when available.',N'Policy',N'Detail',N'Excel'),
(N'COMMISSION-CARRIER-STATEMENTS',N'Carrier Commission Statements',N'Imported carrier statement totals, chargebacks, currency, and recorded reconciliation status.',N'Commission',N'Financial',N'Excel');

INSERT INTO Core.ReportDefinition (ReportDefinitionId,TenantId,ReportCode,ReportName,Description,ModuleCode,ReportTypeCode,OutputFormats,IsSystemReport,IsActive,CreatedDateUtc,IsDeleted)
SELECT NEWID(), NULL, r.ReportCode, r.ReportName, r.Description, r.ModuleCode, r.ReportTypeCode, r.OutputFormats,
       1, 1, SYSUTCDATETIME(), 0
FROM @Reports r
WHERE NOT EXISTS (SELECT 1 FROM Core.ReportDefinition d WHERE d.ReportCode = r.ReportCode AND d.IsDeleted = 0);";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, cancellationToken: cancellationToken));
    }

    [HttpGet("definitions/{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || !CanAccess(tenantId)) return Forbid();
        await EnsureReportDataAsync(null, cancellationToken);
        var item = await _service.GetByIdAsync(id, cancellationToken);
        if (item is null || (item.TenantId.HasValue && item.TenantId != tenantId)) return NotFound();
        SetCapabilities(item, tenantId);
        return Ok(item);
    }

    [HttpGet("definitions")]
    public async Task<IActionResult> SearchDefinitions([FromQuery] Guid? tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
    {
        tenantId ??= AuthenticatedRequestContext.GetTenantId(User);
        if (tenantId is not Guid tenant || !CanAccess(tenant)) return Forbid();
        await EnsureReportDataAsync(tenantId, cancellationToken);
        var result = await _service.SearchDefinitionsAsync(tenant, searchTerm, pageNumber, pageSize, cancellationToken);
        foreach (var report in result.Items) SetCapabilities(report, tenant);
        return Ok(result);
    }

    [HttpGet("executions")]
    public async Task<IActionResult> SearchExecutions([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
    {
        if (!CanAccess(tenantId)) return Forbid();
        await EnsureReportDataAsync(tenantId, cancellationToken);
        return Ok(await _service.SearchExecutionsAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken));
    }

    [HttpGet("schedules")]
    public async Task<IActionResult> SearchSchedules([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken cancellationToken)
    {
        if (!CanAccess(tenantId)) return Forbid();
        await EnsureReportDataAsync(tenantId, cancellationToken);
        const string sql = @"
SELECT s.ReportScheduleId, s.TenantId, s.ReportDefinitionId, d.ReportName, d.ModuleCode,
       s.FrequencyCode, s.OutputFormat, s.DeliveryEmail, s.IsActive, s.NextRunDateUtc, s.CreatedDateUtc
FROM Core.ReportSchedule s
JOIN Core.ReportDefinition d ON d.ReportDefinitionId = s.ReportDefinitionId
WHERE s.TenantId = @TenantId AND s.IsDeleted = 0 AND (d.TenantId IS NULL OR d.TenantId = @TenantId)
  AND s.DeliveryEmail <> N'ops@agencybinder.local'
  AND (@SearchTerm IS NULL OR @SearchTerm = '' OR d.ReportName LIKE '%' + @SearchTerm + '%' OR d.ModuleCode = @SearchTerm)
ORDER BY s.NextRunDateUtc, d.ReportName;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var items = (await cn.QueryAsync<ReportScheduleDto>(new CommandDefinition(sql, new { TenantId = tenantId, SearchTerm = searchTerm }, cancellationToken: cancellationToken))).AsList();
        return Ok(new PagedResult<ReportScheduleDto> { Items = items, TotalCount = items.Count, PageNumber = 1, PageSize = items.Count });
    }

    [HttpPost("definitions/{id:guid}/run")]
    public IActionResult Run(Guid id, [FromBody] RunReportRequest request)
    {
        if (!CanAccess(request.TenantId, "REPORT_EXPORT")) return Forbid();
        return Problem("Stored executions are unavailable. Use Preview or Download for reports with verified data sources.", statusCode: 501);
    }

    [HttpGet("definitions/{id:guid}/download")]
    public async Task<IActionResult> DownloadDefinition(Guid id, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        if (!CanAccess(tenantId, "REPORT_EXPORT")) return Forbid();
        await EnsureReportDataAsync(tenantId, cancellationToken);
        const string sql = @"
SELECT ReportDefinitionId, ReportCode, ReportName, Description, ModuleCode, ReportTypeCode, OutputFormats, IsActive, CreatedDateUtc
FROM Core.ReportDefinition
WHERE ReportDefinitionId = @Id AND (TenantId IS NULL OR TenantId = @TenantId) AND IsActive = 1 AND IsDeleted = 0;";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var report = await cn.QuerySingleOrDefaultAsync<ReportDefinitionDto>(new CommandDefinition(sql, new { Id = id, TenantId = tenantId }, cancellationToken: cancellationToken));
        if (report is null) return NotFound();
        if (!TryGetReportSource(report.ReportCode, out var source)) return UnsupportedReport();
        if (!CanAccess(tenantId, source.Permission)) return Forbid();
        var started = DateTime.UtcNow;
        var preview = await LoadPreviewAsync(cn, tenantId, report, source, cancellationToken);

        var executionId = Guid.NewGuid();
        const string insertSql = @"
INSERT INTO Core.ReportExecution (ReportExecutionId, TenantId, ReportDefinitionId, ReportScheduleId, StatusCode, OutputFormat, StoragePath, FileSizeBytes, [RowCount], StartedDateUtc, CompletedDateUtc, ErrorMessage, CreatedDateUtc, IsDeleted)
VALUES (@ExecutionId, @TenantId, @ReportDefinitionId, NULL, N'Completed', N'Excel', NULL, @FileSizeBytes, @RowCount, @Started, SYSUTCDATETIME(), NULL, SYSUTCDATETIME(), 0);";
        var fileName = $"{SafeFileName(report.ReportName)}-{DateTime.UtcNow:yyyyMMddHHmmss}.xls";
        var bytes = BuildExcelHtmlWorkbook(report.ReportName, [preview]);
        await cn.ExecuteAsync(new CommandDefinition(insertSql, new { ExecutionId = executionId, TenantId = tenantId, report.ReportDefinitionId, FileSizeBytes = bytes.Length, preview.RowCount, Started = started }, cancellationToken: cancellationToken));
        return File(bytes, "application/vnd.ms-excel", fileName);
    }

    [HttpGet("definitions/{id:guid}/preview")]
    public async Task<IActionResult> PreviewDefinition(Guid id, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        if (!CanAccess(tenantId)) return Forbid();
        await EnsureReportDataAsync(tenantId, cancellationToken);
        const string sql = @"
SELECT ReportDefinitionId, ReportCode, ReportName, Description, ModuleCode, ReportTypeCode, OutputFormats, IsActive, CreatedDateUtc
FROM Core.ReportDefinition
WHERE ReportDefinitionId = @Id AND (TenantId IS NULL OR TenantId = @TenantId) AND IsActive = 1 AND IsDeleted = 0;";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var report = await cn.QuerySingleOrDefaultAsync<ReportDefinitionDto>(new CommandDefinition(sql, new { Id = id, TenantId = tenantId }, cancellationToken: cancellationToken));
        if (report is null) return NotFound();
        if (!TryGetReportSource(report.ReportCode, out var source)) return UnsupportedReport();
        if (!CanAccess(tenantId, source.Permission)) return Forbid();
        return Ok(await LoadPreviewAsync(cn, tenantId, report, source, cancellationToken));
    }

    [HttpPost("definitions/download")]
    public async Task<IActionResult> DownloadDefinitions([FromBody] DownloadReportsRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, "REPORT_EXPORT")) return Forbid();
        await EnsureReportDataAsync(request.TenantId, cancellationToken);
        const string sql = @"
SELECT ReportDefinitionId, ReportCode, ReportName, Description, ModuleCode, ReportTypeCode, OutputFormats, IsActive, CreatedDateUtc
FROM Core.ReportDefinition
WHERE IsDeleted = 0 AND IsActive = 1 AND (TenantId IS NULL OR TenantId = @TenantId)
  AND (@SearchTerm IS NULL OR @SearchTerm = '' OR ReportName LIKE '%' + @SearchTerm + '%' OR Description LIKE '%' + @SearchTerm + '%' OR ModuleCode LIKE '%' + @SearchTerm + '%')
ORDER BY ModuleCode, ReportName;";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var reports = (await cn.QueryAsync<ReportDefinitionDto>(new CommandDefinition(sql, new { request.SearchTerm, request.TenantId }, cancellationToken: cancellationToken))).AsList();
        if (!string.IsNullOrWhiteSpace(request.ModuleCode))
            reports = reports.Where(r => r.ModuleCode.Equals(request.ModuleCode, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!string.IsNullOrWhiteSpace(request.Format) && !request.Format.Equals("Excel", StringComparison.OrdinalIgnoreCase))
            return BadRequest("Bulk report downloads support Excel only.");
        if (request.ReportDefinitionIds is { Count: > 0 })
        {
            reports = reports.Where(r => request.ReportDefinitionIds.Contains(r.ReportDefinitionId)).ToList();
            if (reports.Count != request.ReportDefinitionIds.Distinct().Count()) return NotFound();
        }

        var fileName = $"reports-export-{DateTime.UtcNow:yyyyMMddHHmmss}.xls";
        if (reports.Count == 0) return NotFound();
        var previews = new List<ReportPreviewDto>();
        foreach (var report in reports)
        {
            if (!TryGetReportSource(report.ReportCode, out var source)) return UnsupportedReport();
            if (!CanAccess(request.TenantId, source.Permission)) return Forbid();
            previews.Add(await LoadPreviewAsync(cn, request.TenantId, report, source, cancellationToken));
        }
        var bytes = BuildExcelHtmlWorkbook("Reports Export", previews);
        return File(bytes, "application/vnd.ms-excel", fileName);
    }

    [HttpPost("schedules")]
    public IActionResult Schedule([FromBody] ScheduleReportRequest request)
    {
        if (!CanAccess(request.TenantId, "REPORT_EXPORT")) return Forbid();
        return Problem("Scheduled report delivery is unavailable.", statusCode: 501);
    }

    [HttpPost("schedules/{id:guid}/status")]
    public async Task<IActionResult> SetScheduleStatus(Guid id, [FromQuery] bool isActive, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || !CanAccess(tenantId, "REPORT_EXPORT")) return Forbid();
        if (isActive) return Problem("Scheduled report delivery is unavailable.", statusCode: 501);
        const string sql = "UPDATE Core.ReportSchedule SET IsActive = @IsActive, ModifiedDateUtc = SYSUTCDATETIME() WHERE ReportScheduleId = @Id AND TenantId = @TenantId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, TenantId = tenantId, IsActive = isActive }, cancellationToken: cancellationToken));
        return affected == 0 ? NotFound() : NoContent();
    }

    [HttpDelete("schedules/{id:guid}")]
    public async Task<IActionResult> DeleteSchedule(Guid id, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || !CanAccess(tenantId, "REPORT_EXPORT")) return Forbid();
        const string sql = "UPDATE Core.ReportSchedule SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME() WHERE ReportScheduleId = @Id AND TenantId = @TenantId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, TenantId = tenantId }, cancellationToken: cancellationToken));
        return affected == 0 ? NotFound() : NoContent();
    }

    private static string InferDataType(string field)
        => field.Contains("Date", StringComparison.OrdinalIgnoreCase) || field is "Effective" or "RenewalDate" or "DueDate" ? "Date" :
           field.Contains("Premium", StringComparison.OrdinalIgnoreCase) || field is "Balance" or "Incurred" or "Commission" or "Book" or "CommissionAmount" or "ChargebackAmount" or "NetReceivedAmount" ? "Currency" :
           field.EndsWith("Count", StringComparison.Ordinal) || field is "TermNumber" or "DaysPastDue" or "ResponseDays" or "RequestVersion" or "Leads" or "Opportunities" or "Won" or "Sent" or "Opened" or "Current" or "Prior" ? "Number" : "Text";

    private static byte[] BuildExcelHtmlWorkbook(string title, IReadOnlyList<ReportPreviewDto> reports)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<html xmlns:o=\"urn:schemas-microsoft-com:office:office\" xmlns:x=\"urn:schemas-microsoft-com:office:excel\" xmlns=\"http://www.w3.org/TR/REC-html40\">");
        sb.AppendLine("<head><meta charset=\"utf-8\"><style>th{background:#eef6ff;color:#172f70;font-weight:700}td,th{border:1px solid #dde5f0;padding:6px;mso-number-format:'\\@';} .title{font-size:18px;font-weight:700;background:#f8fafc}</style></head><body>");
        foreach (var report in reports)
        {
            sb.AppendLine("<table>");
            sb.Append("<tr><td class=\"title\" colspan=\"").Append(report.Columns.Count).Append("\">").Append(Html(report.ReportName)).Append("</td></tr>");
            sb.AppendLine("<tr>");
            foreach (var column in report.Columns) sb.Append("<th>").Append(Html(column.Header)).Append("</th>");
            sb.AppendLine("</tr>");
            foreach (var row in report.Rows)
            {
                sb.Append("<tr>");
                foreach (var column in report.Columns) sb.AppendCell(row.GetValueOrDefault(column.Field, string.Empty));
                sb.AppendLine("</tr>");
            }
            sb.AppendLine("</table><br/>");
        }
        sb.AppendLine("</table></body></html>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Select(ch => invalid.Contains(ch) ? '-' : ch).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "report" : cleaned.Replace(' ', '-').ToLowerInvariant();
    }

    private static string Html(string? value) => System.Net.WebUtility.HtmlEncode(value ?? string.Empty);
}

file static class ReportExcelHtmlExtensions
{
    public static StringBuilder AppendCell(this StringBuilder builder, string value)
        => builder.Append("<td>").Append(System.Net.WebUtility.HtmlEncode(value)).Append("</td>");
}
