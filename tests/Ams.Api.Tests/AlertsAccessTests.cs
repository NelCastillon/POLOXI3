using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Alerts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class AlertsAccessTests
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _actor = Guid.NewGuid();
    private readonly Guid _alert = Guid.NewGuid();
    private readonly AlertService _service = new();

    [Theory]
    [InlineData("TENANT_ADMIN")]
    [InlineData("SYSTEM_ADMIN")]
    public async Task ForeignAlertCannotBeMutated(string role)
    {
        _service.Alert = new() { TenantId = Guid.NewGuid() };
        Assert.IsType<NotFoundResult>(await Create(role).Resolve(_alert, new()));
        Assert.Null(_service.Mutation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcknowledgmentUsesCallerAndReportsActualOutcome(bool changed)
    {
        _service.Alert = new() { TenantId = _tenant };
        _service.Changed = changed;
        var request = new AcknowledgeAlertRequest { AcknowledgedByUserId = Guid.NewGuid() };
        var response = await Create("TENANT_ADMIN").Acknowledge(_alert, request);
        if (changed) Assert.IsType<NoContentResult>(response);
        else Assert.IsType<ConflictObjectResult>(response);
        Assert.Equal(_actor, request.AcknowledgedByUserId);
        Assert.Equal(_tenant, request.TenantScope);
        Assert.False(request.PlatformAlert);
    }

    [Fact]
    public async Task OnlySystemAdminCanMutatePlatformAlert()
    {
        _service.Alert = new();
        _service.Changed = true;
        Assert.IsType<NotFoundResult>(await Create("TENANT_ADMIN").Resolve(_alert, new()));
        Assert.Null(_service.Mutation);
        Assert.IsType<NoContentResult>(await Create("SYSTEM_ADMIN").Resolve(_alert, new()));
        Assert.True(_service.Mutation!.PlatformAlert);
    }

    [Fact]
    public async Task TenantOpenCountUsesTenantAndActiveFilter()
    {
        Assert.IsType<OkObjectResult>(await Create("TENANT_ADMIN").GetOpenCount());
        Assert.Equal(_tenant, _service.SearchTenant);
        Assert.Equal(true, _service.OpenOnly);
    }

    private AlertsController Create(string role) => new(_service)
    {
        ControllerContext = new() { HttpContext = new DefaultHttpContext
        {
            User = new(new ClaimsIdentity([new("tenant_id", _tenant.ToString()),
                new(ClaimTypes.NameIdentifier, _actor.ToString()), new(ClaimTypes.Role, role)], "Test"))
        } }
    };

    private sealed class AlertService : IAlertService
    {
        public AlertDto? Alert { get; set; }
        public bool Changed { get; set; }
        public AlertMutationRequest? Mutation { get; private set; }
        public Guid? SearchTenant { get; private set; }
        public bool? OpenOnly { get; private set; }
        public Task<PagedResult<AlertDto>> SearchAsync(string? searchTerm, string? statusCode, string? severityCode, string? regionCode, Guid? tenantId, bool? openOnly, int pageNumber, int pageSize, CancellationToken cancellationToken)
        {
            SearchTenant = tenantId;
            OpenOnly = openOnly;
            return Task.FromResult(new PagedResult<AlertDto>());
        }
        public Task<AlertDto?> GetByIdAsync(Guid alertId, CancellationToken cancellationToken) => Task.FromResult(Alert);
        public Task<bool> AcknowledgeAsync(Guid alertId, AcknowledgeAlertRequest request, CancellationToken cancellationToken) => Write(request);
        public Task<bool> ResolveAsync(Guid alertId, ResolveAlertRequest request, CancellationToken cancellationToken) => Write(request);
        public Task<bool> AssignAsync(Guid alertId, AssignAlertRequest request, CancellationToken cancellationToken) => Write(request);
        public Task<bool> EscalateAsync(Guid alertId, EscalateAlertRequest request, CancellationToken cancellationToken) => Write(request);
        public Task<int> GetOpenCountAsync(CancellationToken cancellationToken) => Task.FromResult(0);
        private Task<bool> Write(AlertMutationRequest request)
        {
            Mutation = request;
            return Task.FromResult(Changed);
        }
    }
}
