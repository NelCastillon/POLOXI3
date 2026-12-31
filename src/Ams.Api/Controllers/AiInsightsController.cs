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
[Route("analytics/ai")]
public sealed class AiInsightsController(IAiService service, ISqlConnectionFactory connectionFactory) : ControllerBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string LegacySampleTitle = "17 accounts at high renewal risk — $312K premium at stake";

    [HttpGet]
    public async Task<IActionResult> GetInsights([FromQuery] Guid tenantId, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
    {
        if (!CanView(tenantId)) return Forbid();
        if (pageNumber < 1 || pageSize is < 1 or > 100 || (long)(pageNumber - 1) * pageSize > int.MaxValue)
            return BadRequest("Invalid insight pagination.");
        return Ok(await service.GetInsightsAsync(tenantId, pageNumber, pageSize, cancellationToken));
    }

    [HttpGet("insight-cards")]
    public async Task<IActionResult> GetInsightCards([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken cancellationToken)
    {
        if (!CanView(tenantId)) return Forbid();
        const string sql = """
            IF OBJECT_ID(N'Ai.InsightRecord', N'U') IS NOT NULL
                SELECT InsightRecordId, JsonData, Status
                FROM Ai.InsightRecord
                WHERE TenantId = @TenantId AND Kind = N'Insight' AND IsDeleted = 0 AND Name <> @LegacySampleTitle
                  AND (@SearchTerm IS NULL OR @SearchTerm = N'' OR Name LIKE N'%' + @SearchTerm + N'%' OR JsonData LIKE N'%' + @SearchTerm + N'%')
                ORDER BY CreatedDateUtc DESC, InsightRecordId;
            """;
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var records = await cn.QueryAsync<(Guid Id, string Json, string Status)>(new CommandDefinition(sql,
            new { TenantId = tenantId, SearchTerm = searchTerm, LegacySampleTitle }, cancellationToken: cancellationToken));
        var rows = new List<AiInsightCardDto>();
        foreach (var record in records)
        {
            var item = JsonSerializer.Deserialize<AiInsightCardDto>(record.Json, JsonOptions);
            if (item is null) continue;
            item.Id = record.Id;
            item.TenantId = tenantId;
            item.Dismissed = string.Equals(record.Status, "Dismissed", StringComparison.OrdinalIgnoreCase);
            item.TaskCreated = false;
            rows.Add(item);
        }
        return Ok(new PagedResult<AiInsightCardDto> { Items = rows, TotalCount = rows.Count, PageNumber = 1, PageSize = rows.Count });
    }

    [HttpGet("assistant-config")]
    public IActionResult GetAssistantConfig([FromQuery] Guid tenantId) =>
        CanView(tenantId) ? Ok(new AiAssistantConfigDto()) : Forbid();

    [HttpPost("assistant/ask")]
    public IActionResult Ask([FromBody] AiAssistantAskRequest request) =>
        CanView(request.TenantId)
            ? Problem("Analytics chat is not connected to a verified answer source.", statusCode: StatusCodes.Status501NotImplemented)
            : Forbid();

    [HttpPost("insights/{id:guid}/dismiss")]
    public async Task<IActionResult> Dismiss(Guid id, [FromQuery] bool dismissed, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || !CanView(tenantId)) return Forbid();
        if (AuthenticatedRequestContext.GetUserId(User) is not Guid actor || actor == Guid.Empty) return Forbid();
        const string sql = """
            IF OBJECT_ID(N'Ai.InsightRecord', N'U') IS NOT NULL
            BEGIN
                UPDATE Ai.InsightRecord
                SET Status = @Status, JsonData = JSON_MODIFY(JsonData, '$.dismissed', @Dismissed),
                    ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @Actor
                WHERE InsightRecordId = @Id AND TenantId = @TenantId AND Kind = N'Insight' AND IsDeleted = 0 AND Name <> @LegacySampleTitle;
                SELECT @@ROWCOUNT;
            END
            ELSE SELECT 0;
            """;
        using var cn = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await cn.ExecuteScalarAsync<int>(new CommandDefinition(sql,
            new { Id = id, TenantId = tenantId, Actor = actor, Status = dismissed ? "Dismissed" : "Active", Dismissed = dismissed, LegacySampleTitle },
            cancellationToken: cancellationToken));
        return affected == 1 ? NoContent() : NotFound();
    }

    [HttpPost("insights/{id:guid}/task")]
    public IActionResult CreateTask() =>
        AuthenticatedRequestContext.GetTenantId(User) is Guid tenantId && CanView(tenantId)
            ? Problem("Insight task creation is not connected to a task workflow.", statusCode: StatusCodes.Status501NotImplemented)
            : Forbid();

    private bool CanView(Guid tenantId) => User.Identity?.IsAuthenticated == true
        && AuthenticatedRequestContext.HasTenantAccess(User, tenantId)
        && AuthenticatedRequestContext.GetGrantedPermissions(User).Intersect(["NAV_ALL", "REPORT_VIEW"], StringComparer.OrdinalIgnoreCase).Any();
}
