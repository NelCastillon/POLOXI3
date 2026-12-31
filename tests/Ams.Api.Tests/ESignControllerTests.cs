using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Documents;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class ESignControllerTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _actorId = Guid.NewGuid();
    private readonly TestService _service = new();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelUsesRouteIdAndAuthenticatedActorAndReportsConflict(bool canceled)
    {
        _service.Canceled = canceled;
        var routeId = Guid.NewGuid();
        var result = await Create().Void(routeId, new(_tenantId, Guid.NewGuid(), "Duplicate", Guid.NewGuid()), default);

        Assert.Equal(new VoidESignRequest(_tenantId, routeId, "Duplicate", _actorId), _service.Request);
        if (canceled) Assert.IsType<NoContentResult>(result);
        else Assert.IsType<ConflictObjectResult>(result);
    }

    [Fact]
    public async Task ForeignTenantCannotCancelARequest()
    {
        Assert.IsType<ForbidResult>(await Create().Void(Guid.NewGuid(), new(Guid.NewGuid(), Guid.NewGuid(), null), default));
        Assert.Null(_service.Request);
    }

    [Fact]
    public void UnsupportedReminderDoesNotReportDelivery()
    {
        var result = Assert.IsType<ObjectResult>(Create().Remind(Guid.NewGuid(), _tenantId));
        Assert.Equal(StatusCodes.Status501NotImplemented, result.StatusCode);
    }

    private ESignController Create() => new(_service)
    {
        ControllerContext = new()
        {
            HttpContext = new DefaultHttpContext
            {
                User = new(new ClaimsIdentity([new("tenant_id", _tenantId.ToString()),
                    new(ClaimTypes.NameIdentifier, _actorId.ToString()), new("permission", "POLICY_MANAGE")], "Test"))
            }
        }
    };

    private sealed class TestService : IESignService
    {
        public VoidESignRequest? Request { get; private set; }
        public bool Canceled { get; set; }

        public Task<bool> VoidAsync(VoidESignRequest request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(Canceled);
        }

        public Task<IReadOnlyList<ESignRequestDto>> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ESignRequestDto?> GetByIdAsync(Guid tenantId, Guid eSignRequestId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Guid> SendAsync(SendESignRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ProcessDocuSignCallbackAsync(ProcessDocuSignCallbackRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
