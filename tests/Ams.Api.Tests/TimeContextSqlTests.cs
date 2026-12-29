using System.Security.Claims;
using System.Text.Json;
using Ams.Api.Controllers;
using Ams.Application.Common.Time;
using Ams.Application.Common.Dtos;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Api.Tests;

public sealed class TimeContextSqlTests
{
    [Fact]
    public async Task ContextAndOptions_UseAuthenticatedDatabaseIdentity()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Ams.Api/appsettings.json"));
        using var settings = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection") ?? settings.RootElement.GetProperty("ConnectionStrings").GetProperty("DefaultConnection").GetString()!;
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = connectionString }));
        using var cn = await factory.CreateOpenConnectionAsync();
        var actor = await cn.QueryFirstAsync<Actor>("SELECT TOP(1) u.UserId,u.TenantId,u.TimeZoneCode AS UserTimeZoneId,t.TimeZoneId AS TenantTimeZoneId FROM IAM.[User] u JOIN Core.Tenant t ON t.TenantId=u.TenantId AND t.IsDeleted=0 WHERE u.IsDeleted=0 ORDER BY u.UserId;");
        var controller = Create(factory, actor.UserId, actor.TenantId);
        var context = Assert.IsType<TimeContextDto>(Assert.IsType<OkObjectResult>(await controller.Get(CancellationToken.None)).Value);
        Assert.Equal(actor.UserTimeZoneId, context.UserTimeZoneId);
        Assert.Equal(actor.TenantTimeZoneId, context.TenantTimeZoneId);
        var options = Assert.IsType<string[]>(Assert.IsType<OkObjectResult>(await controller.Options(CancellationToken.None)).Value);
        Assert.Equal((await cn.QueryAsync<string>("SELECT TimeZoneName FROM Master.TimeZone WHERE IsActive=1 ORDER BY TimeZoneName;")).ToArray(), options);
        var other = await cn.QueryFirstAsync<Guid>("SELECT TOP(1) TenantId FROM Core.Tenant WHERE TenantId<>@TenantId AND IsDeleted=0;", new { actor.TenantId });
        Assert.IsType<NotFoundResult>(await Create(factory, actor.UserId, other).Get(CancellationToken.None));
        Assert.IsType<NotFoundResult>(await Create(factory, Guid.NewGuid(), actor.TenantId).Get(CancellationToken.None));
        foreach (var role in new[] { "TENANT_ADMIN", "SYSTEM_ADMIN" })
        {
            var scoped = Create(factory, actor.UserId, actor.TenantId);
            ((ClaimsIdentity)scoped.User.Identity!).AddClaim(new Claim(ClaimTypes.Role, role));
            Assert.IsType<OkObjectResult>(await scoped.Options(CancellationToken.None));
            Assert.IsType<NotFoundResult>(await Create(factory, actor.UserId, other).Options(CancellationToken.None));
        }
        var portal = new PortalAdminController(factory) { ControllerContext = controller.ControllerContext };
        ((ClaimsIdentity)portal.User.Identity!).AddClaim(new Claim(ClaimTypes.Role, "TENANT_ADMIN"));
        var profile = await cn.QuerySingleOrDefaultAsync<PortalMyAccountDto>("SELECT TenantId,TimeZone FROM Portal.MyAccountProfile WHERE TenantId=@TenantId AND IsDeleted=0;", new { actor.TenantId });
        Assert.NotNull(profile);
        profile.TimeZone = "invalid/not-a-catalog-timezone";
        Assert.IsType<BadRequestObjectResult>(await portal.UpdateMyAccount(actor.TenantId, profile, CancellationToken.None));
        Assert.IsType<BadRequestObjectResult>(await portal.UpdateMyAccountProfile(new UpdatePortalMyAccountRequest { TenantId = actor.TenantId, TimeZone = profile.TimeZone }, CancellationToken.None));
        var unchanged = await controller.Get(CancellationToken.None);
        Assert.Equal(context, Assert.IsType<TimeContextDto>(Assert.IsType<OkObjectResult>(unchanged).Value));
    }
    private static TimeContextController Create(SqlConnectionFactory factory, Guid user, Guid tenant) => new(factory)
    {
        ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString()), new Claim("tenant_id", tenant.ToString())], "Test")) } }
    };
    private sealed class Actor
    {
        public Guid UserId { get; set; }
        public Guid TenantId { get; set; }
        public string? UserTimeZoneId { get; set; }
        public string? TenantTimeZoneId { get; set; }
    }
}
