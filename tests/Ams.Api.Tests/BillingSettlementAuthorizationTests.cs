using System.Reflection;
using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Billing;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class BillingSettlementAuthorizationTests
{
    [Theory]
    [InlineData("BILLING_VIEW", true, false)]
    [InlineData("BILLING_MANAGE", true, true)]
    [InlineData("BILLING_CONFIG_MANAGE", false, false)]
    [InlineData("COMMISSION_VIEW", false, false)]
    public void BillingPermissionsAreSeparated(string permission, bool canView, bool canManage)
    {
        var tenant = Guid.NewGuid();
        var user = Principal(tenant, Guid.NewGuid(), permission);
        Assert.Equal(canView, AuthenticatedRequestContext.CanViewBilling(user, tenant));
        Assert.Equal(canManage, AuthenticatedRequestContext.CanManageBilling(user, tenant));
        Assert.False(AuthenticatedRequestContext.CanViewBilling(user, Guid.NewGuid()));
        Assert.False(AuthenticatedRequestContext.CanManageBilling(user, Guid.Empty));
    }

    [Theory]
    [InlineData("COMMISSION_VIEW", true, false)]
    [InlineData("COMMISSION_MANAGE", true, true)]
    [InlineData("COMMISSION_CONFIG_MANAGE", false, false)]
    public void CommissionApprovalRequiresOperationalPermission(string permission, bool canView, bool canManage)
    {
        var tenant = Guid.NewGuid();
        var user = Principal(tenant, Guid.NewGuid(), permission);
        Assert.Equal(canView, AuthenticatedRequestContext.CanViewCommissions(user, tenant));
        Assert.Equal(canManage, AuthenticatedRequestContext.CanManageCommissions(user, tenant));
        Assert.False(AuthenticatedRequestContext.CanManageCommissions(user, Guid.NewGuid()));
    }

    [Fact]
    public async Task AllocationRejectsViewOnlyAndCrossTenantRequestsWithoutCallingService()
    {
        var tenant = Guid.NewGuid();
        var service = DispatchProxy.Create<IAgencyBillService, RecordingService>();
        var proxy = (RecordingService)(object)service;
        var controller = Controller(service, Principal(tenant, Guid.NewGuid(), "BILLING_VIEW"));
        Assert.IsType<ForbidResult>(await controller.Allocate(Request(tenant), CancellationToken.None));
        controller.HttpContext.User = Principal(tenant, Guid.NewGuid(), "BILLING_MANAGE");
        Assert.IsType<ForbidResult>(await controller.Allocate(Request(Guid.NewGuid()), CancellationToken.None));
        Assert.Null(proxy.Allocation);
    }

    [Fact]
    public async Task AllocationUsesAuthenticatedActorInsteadOfRequestActor()
    {
        var tenant = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var service = DispatchProxy.Create<IAgencyBillService, RecordingService>();
        var controller = Controller(service, Principal(tenant, actor, "BILLING_MANAGE"));
        Assert.IsType<OkObjectResult>(await controller.Allocate(Request(tenant) with { UserId = Guid.NewGuid() }, CancellationToken.None));
        Assert.Equal(actor, ((RecordingService)(object)service).Allocation!.UserId);
    }

    [Fact]
    public async Task MutationRequiresNonemptyAuthenticatedActor()
    {
        var tenant = Guid.NewGuid();
        var service = DispatchProxy.Create<IAgencyBillService, RecordingService>();
        var controller = Controller(service, Principal(tenant, Guid.Empty, "BILLING_MANAGE"));
        Assert.IsType<ForbidResult>(await controller.Allocate(Request(tenant), CancellationToken.None));
        Assert.Null(((RecordingService)(object)service).Allocation);
    }

    public static IEnumerable<object[]> MutationNames()
        => typeof(AgencyBillController).GetMethods().Where(x => x.GetCustomAttribute<HttpPostAttribute>() is not null).Select(x => new object[] { x.Name });

    [Theory]
    [MemberData(nameof(MutationNames))]
    public async Task EveryMutationRejectsViewOnlyCrossTenantAndMissingActor(string action)
    {
        var tenant = Guid.NewGuid();
        var service = DispatchProxy.Create<IAgencyBillService, RecordingService>();
        var controller = Controller(service, Principal(tenant, Guid.NewGuid(), "BILLING_VIEW"));
        Assert.IsType<ForbidResult>(await InvokeMutation(controller, action, tenant));
        controller.HttpContext.User = Principal(tenant, Guid.NewGuid(), "BILLING_MANAGE");
        Assert.IsType<ForbidResult>(await InvokeMutation(controller, action, Guid.NewGuid()));
        controller.HttpContext.User = Principal(tenant, Guid.Empty, "BILLING_MANAGE");
        Assert.IsType<ForbidResult>(await InvokeMutation(controller, action, tenant));
        Assert.Null(((RecordingService)(object)service).LastRequest);
    }

    [Theory]
    [MemberData(nameof(MutationNames))]
    public async Task EveryMutationUsesAuthenticatedActor(string action)
    {
        var tenant = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var service = DispatchProxy.Create<IAgencyBillService, RecordingService>();
        var controller = Controller(service, Principal(tenant, actor, "BILLING_MANAGE"));
        Assert.IsNotType<ForbidResult>(await InvokeMutation(controller, action, tenant));
        var request = ((RecordingService)(object)service).LastRequest!;
        Assert.Equal(actor, request.GetType().GetProperty("UserId")!.GetValue(request));
    }

    [Theory]
    [InlineData(true, 400)]
    [InlineData(false, 409)]
    public async Task MutationReturnsActionableValidationAndStateErrors(bool validation, int expectedStatus)
    {
        var tenant = Guid.NewGuid();
        var service = DispatchProxy.Create<IAgencyBillService, RecordingService>();
        ((RecordingService)(object)service).Failure = validation ? new ValidationException("Invalid amount") : new InvalidOperationException("Statement is completed");
        var result = Assert.IsType<ObjectResult>(await Controller(service, Principal(tenant, Guid.NewGuid(), "BILLING_MANAGE")).Allocate(Request(tenant), CancellationToken.None));
        Assert.Equal(expectedStatus, result.StatusCode);
        Assert.Equal(((RecordingService)(object)service).Failure!.Message, Assert.IsType<ProblemDetails>(result.Value).Detail);
    }

    private static Task<IActionResult> InvokeMutation(AgencyBillController controller, string action, Guid tenant)
    {
        var method = typeof(AgencyBillController).GetMethod(action)!;
        var constructor = method.GetParameters()[0].ParameterType.GetConstructors().OrderByDescending(x => x.GetParameters().Length).First();
        var arguments = constructor.GetParameters().Select(parameter =>
        {
            var type = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
            if (type == typeof(Guid)) return (object)(string.Equals(parameter.Name, "TenantId", StringComparison.OrdinalIgnoreCase) ? tenant : Guid.NewGuid());
            if (type == typeof(string)) return "Test evidence";
            if (type == typeof(DateOnly)) return DateOnly.FromDateTime(DateTime.UtcNow);
            if (type == typeof(decimal)) return 1m;
            if (type == typeof(int)) return 1;
            if (type == typeof(bool)) return true;
            throw new InvalidOperationException($"Unsupported test parameter {parameter.Name}");
        }).ToArray();
        return (Task<IActionResult>)method.Invoke(controller, [constructor.Invoke(arguments), CancellationToken.None])!;
    }

    private static AgencyBillController Controller(IAgencyBillService service, ClaimsPrincipal user)
        => new(service) { ControllerContext = new() { HttpContext = new DefaultHttpContext { User = user } } };

    private static ClaimsPrincipal Principal(Guid tenant, Guid actor, string permission)
        => new(new ClaimsIdentity([new("tenant_id", tenant.ToString()), new("sub", actor.ToString()), new("permission", permission)], "Test"));

    private static AllocateAgencyBillPaymentRequest Request(Guid tenant)
        => new(tenant, Guid.NewGuid(), Guid.NewGuid(), null, 1m, null, null, Guid.NewGuid());

    public class RecordingService : DispatchProxy
    {
        public AllocateAgencyBillPaymentRequest? Allocation { get; private set; }
        public object? LastRequest { get; private set; }
        public Exception? Failure { get; set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            LastRequest = args![0];
            Allocation = LastRequest as AllocateAgencyBillPaymentRequest;
            if (Failure is not null) throw Failure;
            if (targetMethod!.ReturnType == typeof(Task)) return Task.CompletedTask;
            return typeof(RecordingService).GetMethod(nameof(Completed), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(targetMethod.ReturnType.GetGenericArguments()[0]).Invoke(null, null);
        }
        private static Task<T> Completed<T>() => Task.FromResult(default(T)!);
    }
}
