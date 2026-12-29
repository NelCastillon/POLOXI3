using System.Reflection;
using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Finance;
using Ams.Application.Features.Payments;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class FinancialCompletionBoundaryTests
{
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
