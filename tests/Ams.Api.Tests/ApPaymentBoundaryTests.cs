using System.Security.Claims;
using System.Reflection;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Finance;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class ApPaymentBoundaryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForeignTenantMutations_DoNotReachService(bool administrator)
    {
        var service = DispatchProxy.Create<IApPaymentService, RejectProxy>();
        var claims = new List<Claim> { new("tenant_id", Guid.NewGuid().ToString()), new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()) };
        if (administrator) claims.Add(new(ClaimTypes.Role, "TENANT_ADMIN"));
        var controller = new ApPaymentsController(service) { ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new(new ClaimsIdentity(claims, "Test")) } } };
        Assert.IsType<ForbidResult>(await controller.Create(new CreateApPaymentRequest { TenantId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<ForbidResult>(await controller.Update(Guid.NewGuid(), new UpdateApPaymentRequest { TenantId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<ForbidResult>(await controller.Search(Guid.NewGuid(), null));
    }

    [Fact]
    public async Task ForeignTenantInvoiceMutations_DoNotReachService()
    {
        var service = DispatchProxy.Create<IApInvoiceService, RejectProxy>();
        var claims = new Claim[] { new("tenant_id", Guid.NewGuid().ToString()), new(ClaimTypes.Role, "TENANT_ADMIN") };
        var controller = new ApInvoicesController(service) { ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new(new ClaimsIdentity(claims, "Test")) } } };
        Assert.IsType<ForbidResult>(await controller.Create(new CreateApInvoiceRequest { TenantId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<ForbidResult>(await controller.Update(Guid.NewGuid(), new UpdateApInvoiceRequest { TenantId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<ForbidResult>(await controller.Search(Guid.NewGuid(), null));
    }

    public class RejectProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => throw new InvalidOperationException("Rejected caller reached service.");
    }
}
