using System.Data;
using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class TimeContextBoundaryTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("invalid", "11111111-1111-1111-1111-111111111111")]
    [InlineData("00000000-0000-0000-0000-000000000000", "11111111-1111-1111-1111-111111111111")]
    [InlineData("11111111-1111-1111-1111-111111111111", null)]
    [InlineData("11111111-1111-1111-1111-111111111111", "00000000-0000-0000-0000-000000000000")]
    public async Task MissingOrInvalidIdentity_IsForbiddenBeforeDatabaseAccess(string? tenant, string? actor)
    {
        var claims = new List<Claim>();
        if (tenant is not null) claims.Add(new("tenant_id", tenant));
        if (actor is not null) claims.Add(new(ClaimTypes.NameIdentifier, actor));
        var controller = new TimeContextController(new RejectConnectionFactory())
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) } }
        };
        Assert.IsType<ForbidResult>(await controller.Get(CancellationToken.None));
        Assert.IsType<ForbidResult>(await controller.Options(CancellationToken.None));
    }

    [Fact]
    public async Task UnauthenticatedIdentity_IsForbiddenForBothEndpoints()
    {
        var controller = new TimeContextController(new RejectConnectionFactory())
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", Guid.NewGuid().ToString()), new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())])) } }
        };
        Assert.IsType<ForbidResult>(await controller.Get(CancellationToken.None));
        Assert.IsType<ForbidResult>(await controller.Options(CancellationToken.None));
    }

    [Fact]
    public void Endpoint_RequiresAuthorizationAndAcceptsNoCallerScope()
    {
        Assert.NotNull(Attribute.GetCustomAttribute(typeof(TimeContextController), typeof(AuthorizeAttribute)));
        Assert.Single(typeof(TimeContextController).GetMethod("Get")!.GetParameters());
        Assert.Equal(typeof(CancellationToken), typeof(TimeContextController).GetMethod("Get")!.GetParameters()[0].ParameterType);
    }

    private sealed class RejectConnectionFactory : ISqlConnectionFactory
    {
        public Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Invalid identities must never access the database.");
    }
}
