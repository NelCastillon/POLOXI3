using Ams.Api.Security;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Time;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/time-context")]
public sealed class TimeContextController(ISqlConnectionFactory factory) : ControllerBase
{
    [HttpGet("options")]
    public async Task<IActionResult> Options(CancellationToken cancellationToken)
    {
        var context = await Get(cancellationToken);
        if (context is not OkObjectResult) return context;
        using var connection = await factory.CreateOpenConnectionAsync(cancellationToken);
        var names = await connection.QueryAsync<string>(new CommandDefinition("SELECT TimeZoneName FROM Master.TimeZone WHERE IsActive=1 ORDER BY TimeZoneName;", cancellationToken: cancellationToken));
        return Ok(names.ToArray());
    }
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var userId = AuthenticatedRequestContext.GetUserId(User);
        var tenantText = User.FindFirst("tenant_id")?.Value ?? User.FindFirst("tenantId")?.Value ?? User.FindFirst("TenantId")?.Value;
        if (User.Identity?.IsAuthenticated != true || !userId.HasValue || userId == Guid.Empty || !Guid.TryParse(tenantText, out var tenantId) || tenantId == Guid.Empty) return Forbid();
        using var connection = await factory.CreateOpenConnectionAsync(cancellationToken);
        var context = await connection.QuerySingleOrDefaultAsync<TimeContextDto>(new CommandDefinition("SELECT u.TimeZoneCode AS UserTimeZoneId,t.TimeZoneId AS TenantTimeZoneId FROM IAM.[User] u JOIN Core.Tenant t ON t.TenantId=u.TenantId AND t.IsDeleted=0 WHERE u.UserId=@userId AND u.TenantId=@tenantId AND u.IsDeleted=0;", new { userId, tenantId }, cancellationToken: cancellationToken));
        return context is null ? NotFound() : Ok(context);
    }
}
