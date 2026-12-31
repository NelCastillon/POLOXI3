using System.Text.Json;
using Ams.Api.Security;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public sealed partial class DashboardController : ControllerBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IDashboardService _service;
    private readonly ISqlConnectionFactory _connectionFactory;

    public DashboardController(IDashboardService service, ISqlConnectionFactory connectionFactory)
    {
        _service = service;
        _connectionFactory = connectionFactory;
    }

    private async Task EnsureDashboardDataAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        const string schemaSql = @"
IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'Analytics') EXEC(N'CREATE SCHEMA Analytics');

IF OBJECT_ID(N'Analytics.DashboardRecord', N'U') IS NULL
BEGIN
    CREATE TABLE Analytics.DashboardRecord
    (
        DashboardRecordId UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID() PRIMARY KEY,
        TenantId UNIQUEIDENTIFIER NOT NULL,
        Kind NVARCHAR(100) NOT NULL,
        Code NVARCHAR(200) NOT NULL,
        Name NVARCHAR(250) NOT NULL,
        Status NVARCHAR(80) NOT NULL,
        JsonData NVARCHAR(MAX) NOT NULL,
        CreatedDateUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CreatedByUserId UNIQUEIDENTIFIER NULL,
        ModifiedDateUtc DATETIME2 NULL,
        ModifiedByUserId UNIQUEIDENTIFIER NULL,
        IsDeleted BIT NOT NULL DEFAULT 0
    );
    CREATE INDEX IX_DashboardRecord_Tenant_Kind ON Analytics.DashboardRecord(TenantId, Kind, IsDeleted);
END;";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(schemaSql, cancellationToken: cancellationToken));

        var kpis = new[]
        {
            new DashboardKpiDefinitionDto { Name = "Retention Rate", Domain = "Retention", Description = "Percentage of expiring policies renewed in the period.", Formula = "Renewed ÷ Expiring", Target = "≥ 88%", Warning = "≥ 80%", Critical = "< 80%", Direction = "Higher is better", Frequency = "Monthly", Owner = "Operations VP", IsActive = true },
            new DashboardKpiDefinitionDto { Name = "New Business Premium", Domain = "Sales", Description = "Total written premium from new accounts in the period.", Formula = "SUM(NewPolicies.Premium)", Target = "$500K", Warning = "$400K", Critical = "$300K", Direction = "Higher is better", Frequency = "Monthly", Owner = "Sales Director", IsActive = true },
            new DashboardKpiDefinitionDto { Name = "Loss Ratio", Domain = "Claims", Description = "Incurred losses as a percentage of earned premium.", Formula = "Losses ÷ Earned Premium", Target = "≤ 65%", Warning = "≤ 75%", Critical = "> 75%", Direction = "Lower is better", Frequency = "Monthly", Owner = "Principals", IsActive = true },
            new DashboardKpiDefinitionDto { Name = "AR Days Outstanding", Domain = "Finance", Description = "Average days invoices remain unpaid.", Formula = "AR Balance ÷ Daily Revenue", Target = "≤ 25d", Warning = "≤ 40d", Critical = "> 40d", Direction = "Lower is better", Frequency = "Monthly", Owner = "CFO", IsActive = false }
        };

        var records = new List<DashboardSeedRecord>();
        records.AddRange(kpis.Select(x => Record(tenantId, "KpiDefinition", Slug(x.Name), x.Name, x.IsActive ? "Active" : "Inactive", x)));

        const string seedSql = """
INSERT INTO Analytics.DashboardRecord (DashboardRecordId,TenantId,Kind,Code,Name,Status,JsonData,CreatedDateUtc,IsDeleted)
SELECT NEWID(),source.TenantId,source.Kind,source.Code,source.Name,source.Status,source.JsonData,SYSUTCDATETIME(),0
FROM OPENJSON(@RecordsJson)
WITH
(
    TenantId UNIQUEIDENTIFIER '$.tenantId',
    Kind NVARCHAR(100) '$.kind',
    Code NVARCHAR(200) '$.code',
    Name NVARCHAR(250) '$.name',
    Status NVARCHAR(80) '$.status',
    JsonData NVARCHAR(MAX) '$.jsonData'
) source
WHERE NOT EXISTS
(
    SELECT 1 FROM Analytics.DashboardRecord existing
    WHERE existing.TenantId=source.TenantId AND existing.Kind=source.Kind AND existing.IsDeleted=0
);
""";
        var recordsJson = JsonSerializer.Serialize(records, JsonOptions);
        await cn.ExecuteAsync(new CommandDefinition(seedSql, new { RecordsJson = recordsJson }, cancellationToken: cancellationToken));
    }

    private static DashboardSeedRecord Record<T>(Guid tenantId, string kind, string code, string name, string status, T data)
        => new(tenantId, kind, code, name, status, JsonSerializer.Serialize(data, JsonOptions));
    private static string Slug(string value) => value.Trim().ToLowerInvariant().Replace(" ", "-").Replace("/", "-");

    private sealed record DashboardSeedRecord(Guid TenantId, string Kind, string Code, string Name, string Status, string JsonData);

    [HttpGet]
    [Authorize]
    public async Task<IActionResult> GetKpi([FromQuery] Guid tenantId, CancellationToken cancellationToken = default)
    {
        if (User.Identity?.IsAuthenticated != true || AuthenticatedRequestContext.GetUserId(User) is not Guid actor || actor == Guid.Empty)
            return Unauthorized();
        if (!AuthenticatedRequestContext.HasTenantAccess(User, tenantId)) return Forbid();

        var admin = AuthenticatedRequestContext.HasIntelligenceAdministratorRole(User);
        var permissions = AuthenticatedRequestContext.GetGrantedPermissions(User);
        bool Allows(params string[] codes) => admin || codes.Any(code => permissions.Contains(code, StringComparer.OrdinalIgnoreCase));
        if (!Allows("DASHBOARD_VIEW", "REPORT_VIEW")) return Forbid();

        var kpi = await _service.GetKpiAsync(tenantId, cancellationToken);
        return Ok(new DashboardKpiDto
        {
            TotalTenants = User.IsInRole("SYSTEM_ADMIN") ? kpi.TotalTenants : null,
            TotalUsers = Allows("USER_VIEW", "USER_MANAGE") ? kpi.TotalUsers : null,
            OpenLeads = Allows("CRM_VIEW") ? kpi.OpenLeads : null,
            OpenOpportunities = Allows("OPPORTUNITY_VIEW", "CRM_VIEW") ? kpi.OpenOpportunities : null,
            ActiveAccounts = Allows("ACCOUNT_VIEW", "ACCOUNT_MANAGE") ? kpi.ActiveAccounts : null,
            ActiveEngagements = Allows("WORKFLOW_VIEW") ? kpi.ActiveEngagements : null,
            OutstandingInvoicesAmount = Allows("BILLING_VIEW", "BILLING_MANAGE") ? kpi.OutstandingInvoicesAmount : null,
            CollectedThisMonthAmount = Allows("BILLING_VIEW", "BILLING_MANAGE") ? kpi.CollectedThisMonthAmount : null,
            PendingApprovals = admin ? kpi.PendingApprovals : null,
            OpenIssues = Allows("WORKFLOW_VIEW") ? kpi.OpenIssues : null,
            PendingCommissionsAmount = Allows("COMMISSION_VIEW", "COMMISSION_MANAGE") ? kpi.PendingCommissionsAmount : null,
            TotalDocuments = Allows("DOCUMENT_VIEW") ? kpi.TotalDocuments : null,
            CanViewPlatform = User.IsInRole("SYSTEM_ADMIN"),
            CanViewReports = Allows("REPORT_VIEW"),
            CanViewAgencyOverview = admin
        });
    }

    [HttpGet("executive")]
    public IActionResult GetExecutive([FromQuery] Guid tenantId)
    {
        if (!CanReadRecords(tenantId)) return Forbid();
        return Problem("The executive snapshot is not connected to verified operational metrics.", statusCode: 501);
    }

    [HttpGet("records/{kind}")]
    public async Task<IActionResult> SearchRecords(string kind, [FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken cancellationToken)
    {
        if (!CanReadRecords(tenantId)) return Forbid();
        if (!IsConfigurationKind(kind))
            return Ok(new PagedResult<DashboardRecordEnvelope> { Items = [], TotalCount = 0, PageNumber = 1, PageSize = 0 });
        await EnsureDashboardDataAsync(tenantId, cancellationToken);
        const string sql = @"SELECT DashboardRecordId, JsonData FROM Analytics.DashboardRecord WHERE TenantId=@TenantId AND Kind=@Kind AND IsDeleted=0 AND (@SearchTerm IS NULL OR @SearchTerm='' OR Name LIKE '%' + @SearchTerm + '%' OR JsonData LIKE '%' + @SearchTerm + '%') ORDER BY CreatedDateUtc DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var rows = (await cn.QueryAsync<(Guid DashboardRecordId, string JsonData)>(new CommandDefinition(sql, new { TenantId = tenantId, Kind = kind, SearchTerm = searchTerm }, cancellationToken: cancellationToken))).ToList();
        return Ok(new PagedResult<DashboardRecordEnvelope> { Items = rows.Select(r => new DashboardRecordEnvelope { Id = r.DashboardRecordId, JsonData = r.JsonData }).ToList(), TotalCount = rows.Count, PageNumber = 1, PageSize = rows.Count });
    }

    [HttpPost("records")]
    public async Task<IActionResult> CreateRecord([FromBody] UpsertDashboardRecordRequest request, CancellationToken cancellationToken)
    {
        if (!CanWriteRecords(request.TenantId)) return Forbid();
        if (!IsConfigurationKind(request.Kind)) return BadRequest("Only dashboard and KPI configuration can be saved here.");
        await EnsureDashboardDataAsync(request.TenantId, cancellationToken);
        var id = Guid.NewGuid();
        const string sql = @"INSERT INTO Analytics.DashboardRecord (DashboardRecordId,TenantId,Kind,Code,Name,Status,JsonData,CreatedDateUtc,IsDeleted) VALUES (@Id,@TenantId,@Kind,@Code,@Name,@Status,@JsonData,SYSUTCDATETIME(),0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.Kind, request.Code, request.Name, request.Status, request.JsonData }, cancellationToken: cancellationToken));
        return Ok(new IdResult { Id = id });
    }

    [HttpPut("records/{id:guid}")]
    public async Task<IActionResult> UpdateRecord(Guid id, [FromBody] UpsertDashboardRecordRequest request, CancellationToken cancellationToken)
    {
        if (!CanWriteRecords(request.TenantId)) return Forbid();
        if (!IsConfigurationKind(request.Kind)) return BadRequest("Only dashboard and KPI configuration can be updated here.");
        const string sql = @"UPDATE Analytics.DashboardRecord SET Code=@Code, Name=@Name, Status=@Status, JsonData=@JsonData, ModifiedDateUtc=SYSUTCDATETIME() WHERE DashboardRecordId=@Id AND TenantId=@TenantId AND Kind=@Kind AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.Kind, request.Code, request.Name, request.Status, request.JsonData }, cancellationToken: cancellationToken));
        return affected == 0 ? NotFound() : NoContent();
    }

    [HttpDelete("records/{id:guid}")]
    public async Task<IActionResult> DeleteRecord(Guid id, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || !CanWriteRecords(tenantId)) return Forbid();
        const string sql = "UPDATE Analytics.DashboardRecord SET IsDeleted=1, ModifiedDateUtc=SYSUTCDATETIME() WHERE DashboardRecordId=@Id AND TenantId=@TenantId AND IsDeleted=0 AND Kind IN (N'CustomDashboard', N'KpiDefinition');";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, TenantId = tenantId }, cancellationToken: cancellationToken));
        return affected == 0 ? NotFound() : NoContent();
    }

    private bool CanReadRecords(Guid tenantId) => User.Identity?.IsAuthenticated == true
        && AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
        && AuthenticatedRequestContext.GetGrantedPermissions(User).Intersect(["NAV_ALL", "DASHBOARD_VIEW", "REPORT_VIEW"], StringComparer.OrdinalIgnoreCase).Any();

    private bool CanWriteRecords(Guid tenantId) => User.Identity?.IsAuthenticated == true
        && AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
        && AuthenticatedRequestContext.HasIntelligenceAdministratorRole(User);

    private static bool IsConfigurationKind(string kind) => kind is "CustomDashboard" or "KpiDefinition";

    public sealed class DashboardRecordEnvelope
    {
        public Guid Id { get; set; }
        public string JsonData { get; set; } = string.Empty;
    }
}
