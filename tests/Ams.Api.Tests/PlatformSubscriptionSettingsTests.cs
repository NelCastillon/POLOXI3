using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.SubscriptionConfig;
using Ams.Application.Features.Tenants;
using Ams.Application.Features.TenantSettings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class PlatformSubscriptionSettingsTests
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _actor = Guid.NewGuid();
    private readonly TenantStub _tenants = new();
    private readonly ConfigStub _config = new();
    private readonly WorkflowStub _workflow = new();

    private PlatformSubscriptionSettingsController Controller(string? role = "SYSTEM_ADMIN", bool withActor = true)
    {
        var claims = new List<Claim>();
        if (role is not null) claims.Add(new(ClaimTypes.Role, role));
        if (withActor) claims.Add(new(ClaimTypes.NameIdentifier, _actor.ToString()));
        return new(_tenants, _config, _workflow)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new(new ClaimsIdentity(claims, role is null ? null : "Test")) } }
        };
    }

    [Fact]
    public void AdapterExplicitlyRequiresPlatformAdmin()
    {
        var attributes = typeof(PlatformSubscriptionSettingsController).GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>();
        Assert.Equal("PlatformAdmin", Assert.Single(attributes).Policy);
        Assert.Empty(typeof(PlatformSubscriptionSettingsController).GetMethods().SelectMany(m => m.GetCustomAttributes(typeof(AllowAnonymousAttribute), true)));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("TENANT_ADMIN", true)]
    [InlineData("SYSTEM_ADMIN", false)]
    public async Task AccessRequiresPlatformRoleAndActor(string? role, bool withActor)
    {
        Assert.IsType<ForbidResult>(await Controller(role, withActor).GetWorkflow(_tenant, "subscription-overview", default));
        Assert.Equal(0, _workflow.Reads);
    }

    [Fact]
    public async Task UnknownAndEmptyTenantsFailClosed()
    {
        Assert.IsType<ForbidResult>(await Controller().GetWorkflow(Guid.Empty, "page", default));
        _tenants.Exists = false;
        Assert.IsType<ForbidResult>(await Controller().GetWorkflow(_tenant, "page", default));
        Assert.Equal(0, _workflow.Reads);
    }

    [Fact]
    public async Task CreatesRejectMismatchedTenantAndPage()
    {
        var controller = Controller();
        Assert.IsType<BadRequestObjectResult>(await controller.CreateConfig(_tenant, new(Guid.NewGuid(), "kind", "code", "name", null, null, null, 0), default));
        Assert.IsType<BadRequestObjectResult>(await controller.CreateWorkflow(_tenant, "page", new() { TenantId = Guid.NewGuid(), PageCode = "page" }, default));
        Assert.IsType<BadRequestObjectResult>(await controller.CreateWorkflow(_tenant, "page", new() { TenantId = _tenant, PageCode = "other" }, default));
        Assert.Equal(0, _config.Writes);
        Assert.Equal(0, _workflow.Writes);
    }

    [Fact]
    public async Task ConfigurationMutationsRejectForeignRecords()
    {
        var id = Guid.NewGuid();
        _config.Item = new() { SubscriptionConfigItemId = id, TenantId = Guid.NewGuid() };
        var controller = Controller();
        Assert.IsType<NotFoundResult>(await controller.UpdateConfig(_tenant, id, new("code", "name", null, null, null, true, 0), default));
        Assert.IsType<NotFoundResult>(await controller.DeleteConfig(_tenant, id, default));
        Assert.Equal(0, _config.Writes);
        _config.Item.TenantId = _tenant;
        Assert.IsType<NoContentResult>(await controller.UpdateConfig(_tenant, id, new("code", "name", null, null, null, true, 0), default));
        Assert.IsType<NoContentResult>(await controller.DeleteConfig(_tenant, id, default));
        Assert.Equal(2, _config.Writes);
    }

    [Fact]
    public async Task WorkflowMutationsRejectForeignIdsAndPages()
    {
        var id = Guid.NewGuid();
        _workflow.Items = [new() { WorkflowItemId = id, TenantId = Guid.NewGuid(), PageCode = "page" }];
        var controller = Controller();
        Assert.IsType<NotFoundResult>(await controller.UpdateWorkflow(_tenant, "page", id, new(), default));
        Assert.IsType<NotFoundResult>(await controller.AdvanceWorkflow(_tenant, "page", id, new(), default));
        Assert.IsType<NotFoundResult>(await controller.DeleteWorkflow(_tenant, "page", id, default));
        _workflow.Items = [new() { WorkflowItemId = id, TenantId = _tenant, PageCode = "other" }];
        Assert.IsType<NotFoundResult>(await controller.DeleteWorkflow(_tenant, "page", id, default));
        Assert.Equal(0, _workflow.Writes);
    }

    [Fact]
    public async Task WorkflowAuditsUseClaimActorForEveryMutation()
    {
        var id = Guid.NewGuid();
        _workflow.Items = [new() { WorkflowItemId = id, TenantId = _tenant, PageCode = "page" }];
        var controller = Controller();
        await controller.CreateWorkflow(_tenant, "page", new() { TenantId = _tenant, PageCode = "page", CreatedByUserId = Guid.NewGuid() }, default);
        Assert.Equal(_actor, _workflow.Actor);
        await controller.UpdateWorkflow(_tenant, "page", id, new() { ModifiedByUserId = Guid.NewGuid() }, default);
        Assert.Equal(_actor, _workflow.Actor);
        await controller.AdvanceWorkflow(_tenant, "page", id, new() { ModifiedByUserId = Guid.NewGuid() }, default);
        Assert.Equal(_actor, _workflow.Actor);
        await controller.DeleteWorkflow(_tenant, "page", id, default);
        Assert.Equal(_actor, _workflow.Actor);
        Assert.Equal(4, _workflow.Writes);
    }

    private sealed class ConfigStub : ISubscriptionConfigService
    {
        public SubscriptionConfigItemDto? Item;
        public int Writes;
        public Task<SubscriptionConfigItemDto?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Item);
        public Task<PagedResult<SubscriptionConfigItemDto>> SearchAsync(Guid tenantId, string kind, string? searchTerm, int pageNumber = 1, int pageSize = 50, CancellationToken ct = default) => Task.FromResult(new PagedResult<SubscriptionConfigItemDto>());
        public Task<Guid> CreateAsync(CreateSubscriptionConfigItemRequest request, CancellationToken ct = default) { Writes++; return Task.FromResult(Guid.NewGuid()); }
        public Task UpdateAsync(Guid id, UpdateSubscriptionConfigItemRequest request, CancellationToken ct = default) { Writes++; return Task.CompletedTask; }
        public Task DeleteAsync(Guid id, CancellationToken ct = default) { Writes++; return Task.CompletedTask; }
    }

    private sealed class WorkflowStub : ISubscriptionSettingsWorkflowService
    {
        public IReadOnlyList<SubscriptionSettingsWorkflowItemDto> Items = [];
        public int Writes, Reads;
        public Guid? Actor;
        public Task<IReadOnlyList<SubscriptionSettingsWorkflowItemDto>> GetByPageAsync(Guid tenantId, string pageCode, CancellationToken cancellationToken = default) { Reads++; return Task.FromResult(Items); }
        public Task<Guid> CreateAsync(CreateSubscriptionSettingsWorkflowItemRequest request, CancellationToken cancellationToken = default) { Writes++; Actor = request.CreatedByUserId; return Task.FromResult(Guid.NewGuid()); }
        public Task UpdateAsync(Guid id, UpdateSubscriptionSettingsWorkflowItemRequest request, CancellationToken cancellationToken = default) { Writes++; Actor = request.ModifiedByUserId; return Task.CompletedTask; }
        public Task AdvanceAsync(Guid id, AdvanceSubscriptionSettingsWorkflowRequest request, CancellationToken cancellationToken = default) { Writes++; Actor = request.ModifiedByUserId; return Task.CompletedTask; }
        public Task DeleteAsync(Guid id, Guid? modifiedByUserId = null, CancellationToken cancellationToken = default) { Writes++; Actor = modifiedByUserId; return Task.CompletedTask; }
    }

    private sealed class TenantStub : ITenantService
    {
        public bool Exists = true;
        public Task<TenantDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(Exists ? new TenantDto { TenantId = id } : null);
        public Task<PagedResult<TenantDto>> SearchAsync(string? searchTerm, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Guid> CreateAsync(CreateTenantRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TenantReadinessDto?> GetReadinessAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task UpdateAsync(Guid id, UpdateTenantRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetStatusAsync(Guid id, string statusCode, Guid? modifiedByUserId = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
