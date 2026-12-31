using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.PortalConfig;
using Ams.Application.Features.PortalInvites;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class PortalAdministrationBoundaryTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ActorId = Guid.NewGuid();

    [Theory]
    [InlineData(typeof(PortalAdminController))]
    [InlineData(typeof(PortalConfigController))]
    [InlineData(typeof(PortalInvitesController))]
    public void AdministrationRoutes_RequirePortalPolicy(Type controller)
        => Assert.Equal("PortalAdministration", Assert.Single(controller.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()).Policy);

    [Fact]
    public async Task ConfigurationMutations_UseSignedInTenantAndReportMissingItem()
    {
        var service = new ConfigService();
        var controller = new PortalConfigController(service) { ControllerContext = Context() };
        var id = Guid.NewGuid();
        Assert.IsType<NotFoundResult>(await controller.Update(id, new("code", "Name", null, null, null, true, 0), default));
        Assert.Equal((TenantId, id), service.Target);
        Assert.IsType<NotFoundResult>(await controller.Delete(id, default));
        Assert.Equal((TenantId, id), service.Target);
        Assert.IsType<ForbidResult>(await controller.Search(Guid.NewGuid(), "General", null));
    }

    [Fact]
    public async Task InvitationCreation_UsesAuthenticatedActorAndHandlesInvalidContact()
    {
        var service = new InviteService();
        var controller = new PortalInvitesController(service) { ControllerContext = Context() };
        var request = new CreatePortalInviteRequest { TenantId = Guid.NewGuid(), CreatedByUserId = Guid.NewGuid() };
        Assert.IsType<ForbidResult>(await controller.Create(request, default));
        Assert.Null(service.CreatedBy);

        request.TenantId = TenantId;
        Assert.IsType<BadRequestObjectResult>(await controller.Create(request, default));
        Assert.Equal(ActorId, service.CreatedBy);
    }

    private static ControllerContext Context() => new()
    {
        HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", TenantId.ToString()), new Claim(ClaimTypes.NameIdentifier, ActorId.ToString())], "Test"))
        }
    };

    private sealed class ConfigService : IPortalConfigService
    {
        public (Guid Tenant, Guid Id) Target { get; private set; }
        public Task<PortalConfigItemDto?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<PagedResult<PortalConfigItemDto>> SearchAsync(Guid tenantId, string kind, string? searchTerm, int pageNumber, int pageSize, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid> CreateAsync(CreatePortalConfigItemRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> UpdateAsync(Guid tenantId, Guid id, UpdatePortalConfigItemRequest request, CancellationToken ct) => DeleteAsync(tenantId, id, ct);
        public Task<bool> DeleteAsync(Guid tenantId, Guid id, CancellationToken ct)
        {
            Target = (tenantId, id);
            return Task.FromResult(false);
        }
    }

    private sealed class InviteService : IPortalInviteService
    {
        public Guid? CreatedBy { get; private set; }
        public Task<Guid> CreateAsync(CreatePortalInviteRequest request, CancellationToken cancellationToken)
        {
            CreatedBy = request.CreatedByUserId;
            return Task.FromResult(Guid.Empty);
        }
        public Task<PortalInviteDto?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<PagedResult<PortalInviteDto>> SearchAsync(Guid tenantId, string? searchTerm, int pageNumber, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
