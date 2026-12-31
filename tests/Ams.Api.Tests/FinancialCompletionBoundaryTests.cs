using System.Reflection;
using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Commissions;
using Ams.Application.Features.Finance;
using Ams.Application.Features.Payments;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class FinancialCompletionBoundaryTests
{
    [Fact]
    public async Task Rollover_RejectsViewOnlyForeignTenantAndMissingActor()
    {
        var tenant = Guid.NewGuid();
        var identity = new ClaimsIdentity([new Claim("tenant_id", tenant.ToString()), new Claim("permission", "FINANCE_VIEW")], "Test");
        var controller = new FinanceController(DispatchProxy.Create<IFinanceService, RejectProxy>())
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } }
        };
        var start = new DateOnly(2027, 1, 1);
        identity.AddClaim(new Claim("permission", "FINANCE_MANAGE"));
        Assert.IsType<ForbidResult>(await controller.OpenNextMonth(tenant, start, default));
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()));
        Assert.IsType<ForbidResult>(await controller.OpenNextMonth(Guid.NewGuid(), start, default));
        Assert.IsType<BadRequestObjectResult>(await controller.OpenNextMonth(tenant, default, default));
        identity.RemoveClaim(identity.FindFirst(c => c.Value == "FINANCE_MANAGE")!);
        Assert.IsType<ForbidResult>(await controller.OpenNextMonth(tenant, start, default));
    }

    [Fact]
    public async Task CommissionPayouts_RejectForeignTenantsViewOnlyAndDirectPaidWrites()
    {
        var tenantId = Guid.NewGuid();
        var identity = new ClaimsIdentity([new Claim("tenant_id", tenantId.ToString()), new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim("permission", "COMMISSION_VIEW")], "Test");
        var controller = new CommissionsController(DispatchProxy.Create<ICommissionService, RejectProxy>())
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } }
        };
        Assert.IsType<ForbidResult>(await controller.CreatePayout(new() { TenantId = tenantId }, CancellationToken.None));
        identity.AddClaim(new Claim("permission", "COMMISSION_MANAGE"));
        Assert.IsType<ForbidResult>(await controller.SearchPayouts(Guid.NewGuid(), null));
        Assert.IsType<ForbidResult>(await controller.CreatePayout(new() { TenantId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<BadRequestObjectResult>(await controller.UpdatePayout(Guid.NewGuid(), new() { TenantId = tenantId, PayoutId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<ConflictObjectResult>(await controller.CreateTransaction(new() { TenantId = tenantId, StatusCode = "Paid" }, CancellationToken.None));
        Assert.IsType<ConflictObjectResult>(await controller.CreateLedger(new() { TenantId = tenantId, PaidDate = new DateOnly(2026, 1, 1) }, CancellationToken.None));
    }

    [Fact]
    public async Task InvoiceAndJournalForeignTenantActions_DoNotReachServices()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", Guid.NewGuid().ToString()), new Claim("permissions", "NAV_ALL")], "Test"));
        var invoices = new InvoicesController(DispatchProxy.Create<IInvoiceService, RejectProxy>()) { ControllerContext = new() { HttpContext = new DefaultHttpContext { User = user } } };
        var finance = new FinanceController(DispatchProxy.Create<IFinanceService, RejectProxy>()) { ControllerContext = new() { HttpContext = new DefaultHttpContext { User = user } } };
        Assert.IsType<ForbidResult>(await invoices.Issue(Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None));
        Assert.IsType<ForbidResult>(await invoices.Void(Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None));
        Assert.IsType<ForbidResult>(await finance.ReverseJournalEntry(Guid.NewGuid(), new ReverseJournalEntryRequest { TenantId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<ForbidResult>(await finance.SearchJournalEntries(Guid.NewGuid(), null));
        Assert.IsType<ForbidResult>(await finance.CreateJournalEntry(new CreateJournalEntryRequest { TenantId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<ForbidResult>(await finance.UpdateJournalEntry(Guid.NewGuid(), new UpdateJournalEntryRequest { TenantId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<ForbidResult>(await finance.SearchGLAccounts(Guid.NewGuid(), null));
        Assert.IsType<ForbidResult>(await finance.CreateGLAccount(new CreateGLAccountRequest { TenantId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<ForbidResult>(await finance.UpdateGLAccount(Guid.NewGuid(), new UpdateGLAccountRequest { TenantId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<ForbidResult>(await finance.CreateAccountingPeriod(new CreateAccountingPeriodRequest { TenantId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<ForbidResult>(await finance.UpdateAccountingPeriod(Guid.NewGuid(), new UpdateAccountingPeriodRequest { TenantId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<ForbidResult>(await finance.SearchBankReconciliations(Guid.NewGuid(), null));
        Assert.IsType<ForbidResult>(await finance.CreateBankReconciliation(new CreateBankReconciliationRequest { TenantId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<ForbidResult>(await finance.UpdateBankReconciliation(Guid.NewGuid(), new UpdateBankReconciliationRequest { TenantId = Guid.NewGuid() }, CancellationToken.None));
        var platform = new PaymentPlatformController(DispatchProxy.Create<IPaymentPlatformService, RejectProxy>()) { ControllerContext = new() { HttpContext = new DefaultHttpContext { User = user } } };
        Assert.IsType<ForbidResult>(await platform.Refund(new RefundPaymentRequest { TenantId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<ForbidResult>(await platform.Void(new VoidPaymentRequest { TenantId = Guid.NewGuid() }, CancellationToken.None));
        Assert.IsType<ForbidResult>(await platform.Reconcile(Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None));
    }

    public class RejectProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => throw new InvalidOperationException("Rejected caller reached service.");
    }
}
