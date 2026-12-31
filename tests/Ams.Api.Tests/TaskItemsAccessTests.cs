using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Operations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class TaskItemsAccessTests
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _actor = Guid.NewGuid();
    private readonly Guid _item = Guid.NewGuid();
    private readonly TaskService _service = new();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SearchScopesPersonalQueueToSignedInUser(bool mine)
    {
        Assert.IsType<OkObjectResult>(await Create("TASK_VIEW").Search(_tenant, null, null, null, mine: mine));
        Assert.Equal(_tenant, _service.Tenant);
        Assert.Equal(mine ? _actor : (Guid?)null, _service.Assignee);
    }

    [Fact]
    public async Task ForeignTenantSearchAndCreateDoNotReachService()
    {
        var controller = Create("TASK_VIEW", "TENANT_ADMIN");
        var foreign = Guid.NewGuid();
        Assert.IsType<ForbidResult>(await controller.Search(foreign, null, null, null));
        Assert.IsType<ForbidResult>(await controller.Create(new() { TenantId = foreign }, default));
        Assert.Null(_service.Tenant);
    }

    [Fact]
    public async Task NavigationPermissionDoesNotGrantTaskAccess()
    {
        var controller = Create("NAV_ALL");
        Assert.IsType<ForbidResult>(await controller.GetById(_item, default));
        Assert.IsType<ForbidResult>(await controller.Update(_item, new(), default));
        Assert.IsType<ForbidResult>(await controller.Delete(_item, default));
        Assert.Null(_service.Tenant);
    }

    [Theory]
    [InlineData("TASK_VIEW")]
    [InlineData("WORKFLOW_VIEW")]
    public async Task ViewPermissionsAllowReadsButNotWrites(string permission)
    {
        var controller = Create(permission);
        Assert.IsType<ForbidResult>(await controller.Create(new() { TenantId = _tenant }, default));
        Assert.IsType<ForbidResult>(await controller.Update(_item, new(), default));
        Assert.IsType<ForbidResult>(await controller.Delete(_item, default));
        Assert.Null(_service.Tenant);
        Assert.IsType<OkObjectResult>(await controller.Search(_tenant, null, null, null));
    }

    [Theory]
    [InlineData("TASK_VIEW", "TENANT_ADMIN")]
    [InlineData("TASK_MANAGE", "CSR")]
    public async Task MissingWritesReportNotFoundAndUseAuthenticatedAuditActor(string permission, string role)
    {
        var controller = Create(permission, role);
        var create = new CreateTaskItemRequest { TenantId = _tenant, CreatedByUserId = Guid.NewGuid() };
        Assert.IsType<OkObjectResult>(await controller.Create(create, default));
        Assert.Equal(_actor, _service.AuditActor);
        var update = new UpdateTaskItemRequest { ModifiedByUserId = Guid.NewGuid() };
        Assert.IsType<NotFoundResult>(await controller.Update(_item, update, default));
        Assert.Equal(_actor, _service.AuditActor);
        Assert.IsType<NotFoundResult>(await controller.Delete(_item, default));
        Assert.Equal(_actor, _service.AuditActor);
        Assert.Equal(_tenant, _service.Tenant);
    }

    private TaskItemsController Create(string permission, string role = "USER") => new(_service)
    {
        ControllerContext = new()
        {
            HttpContext = new DefaultHttpContext
            {
                User = new(new ClaimsIdentity([new("tenant_id", _tenant.ToString()),
                    new(ClaimTypes.NameIdentifier, _actor.ToString()), new(ClaimTypes.Role, role), new("permission", permission)], "Test"))
            }
        }
    };

    private sealed class TaskService : ITaskItemService
    {
        public Guid? Tenant { get; private set; }
        public Guid? Assignee { get; private set; }
        public Guid? AuditActor { get; private set; }

        public Task<TaskItemDto?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
        {
            Tenant = tenantId;
            return Task.FromResult<TaskItemDto?>(null);
        }

        public Task<PagedResult<TaskItemDto>> SearchAsync(Guid tenantId, string? searchTerm, string? stageCode, string? statusCode, int pageNumber, int pageSize, Guid? assignedToUserId, CancellationToken cancellationToken)
        {
            Tenant = tenantId;
            Assignee = assignedToUserId;
            return Task.FromResult(new PagedResult<TaskItemDto>());
        }

        public Task<Guid> CreateAsync(CreateTaskItemRequest request, CancellationToken cancellationToken)
        {
            Tenant = request.TenantId;
            AuditActor = request.CreatedByUserId;
            return Task.FromResult(Guid.NewGuid());
        }

        public Task<bool> UpdateAsync(Guid tenantId, Guid id, UpdateTaskItemRequest request, CancellationToken cancellationToken)
        {
            Tenant = tenantId;
            AuditActor = request.ModifiedByUserId;
            return Task.FromResult(false);
        }

        public Task<bool> DeleteAsync(Guid tenantId, Guid id, Guid modifiedByUserId, CancellationToken cancellationToken)
        {
            Tenant = tenantId;
            AuditActor = modifiedByUserId;
            return Task.FromResult(false);
        }
    }
}
