using System.Collections;
using System.Net;
using System.Reflection;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Web.Components.Pages;
using Ams.Web.Services;
using Microsoft.AspNetCore.Components;
using Xunit;

namespace Ams.Application.Tests;

public sealed class PolicyDetailIntegrityTests
{
    [Fact]
    public async Task ActionGuard_RejectsConcurrentCallsAndReleasesAfterFailure()
    {
        var page = ReadyPage();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        Func<Task> action = async () => { calls++; await release.Task; };
        var first = InvokeAsync(page, "RunPolicyActionAsync", action);
        await InvokeAsync(page, "RunPolicyActionAsync", action);
        Assert.Equal(1, calls);
        release.SetResult();
        await first;
        Assert.False(Get<bool>(page, "_policyActionBusy"));
        await InvokeAsync(page, "RunPolicyActionAsync", (Func<Task>)(() => throw new InvalidOperationException("failure")));
        Assert.False(Get<bool>(page, "_policyActionBusy"));
        await InvokeAsync(page, "RunPolicyActionAsync", (Func<Task>)(() => { calls++; return Task.CompletedTask; }));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ActionGuard_RejectsLoadingAndMismatchedRoutes(bool loading, bool differentRoute)
    {
        var page = ReadyPage();
        Set(page, "_loading", loading);
        if (differentRoute) Set(page, "_loadedPolicyId", Guid.NewGuid());
        var called = false;
        await InvokeAsync(page, "RunPolicyActionAsync", (Func<Task>)(() => { called = true; return Task.CompletedTask; }));
        Assert.False(called);
    }

    [Fact]
    public async Task FailedCoverageDelete_KeepsPendingConfirmationAndReleasesGuard()
    {
        var page = ReadyPage();
        var handler = new Responses(HttpStatusCode.ServiceUnavailable);
        Property(page, "Api", new ApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://test.local/") }));
        var coverage = NewNested("CoverageRow");
        coverage.GetType().GetProperty("CoverageDetailId")!.SetValue(coverage, Guid.NewGuid());
        Set(page, "_coveragePendingDelete", coverage);
        await InvokeAsync(page, "ConfirmCoverageDeleteAsync");
        Assert.Same(coverage, Get<object>(page, "_coveragePendingDelete"));
        Assert.False(Get<bool>(page, "_policyActionBusy"));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task FailedCoverageFieldSave_KeepsBothDialogsOpen()
    {
        var page = ReadyPage();
        var handler = new Responses(HttpStatusCode.ServiceUnavailable);
        Property(page, "Api", new ApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://test.local/") }));
        Set(page, "_policy", MapPolicy());
        var form = Get<object>(page, "_coverageForm");
        form.GetType().GetProperty("IsEdit")!.SetValue(form, true);
        form.GetType().GetProperty("CoverageDetailId")!.SetValue(form, Guid.NewGuid());
        Set(page, "_showCovForm", true);
        Set(page, "_showCoverageFieldRemoval", true);
        await InvokeAsync(page, "ConfirmCoverageFieldRemovalAsync");
        Assert.True(Get<bool>(page, "_showCovForm"));
        Assert.True(Get<bool>(page, "_showCoverageFieldRemoval"));
        Assert.False(Get<bool>(page, "_policyActionBusy"));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public void Accounting_UsesPersistedAmountsAndDoesNotInventMissingBalances()
    {
        var page = ReadyPage();
        var policy = MapPolicy();
        Set(page, "_policy", policy);
        Call(page, "LoadAccountingRows");
        Assert.Null(policy.GetType().GetProperty("BalanceDue")!.GetValue(policy));
        var accounting = new PolicyAccountingDashboardDto(page.PolicyId, Guid.NewGuid(), "P1", "DirectBill", "Posted", "USD", 500m, 25m, 30m, 555m, 120m, 10m, 50m, 450m, 1, null, null, null, null, null, null);
        Set(page, "_accounting", accounting);
        Call(page, "LoadAccountingRows");
        Assert.Equal(120m, policy.GetType().GetProperty("BalanceDue")!.GetValue(policy));
        Assert.Equal(25m, policy.GetType().GetProperty("AgencyFee")!.GetValue(policy));
        Assert.Equal(30m, policy.GetType().GetProperty("TaxesFees")!.GetValue(policy));
        Assert.Equal("Not recorded", policy.GetType().GetProperty("BillingPlan")!.GetValue(policy));
        Property(policy, "BillingPlan", "Monthly");
        Call(page, "LoadAccountingRows");
        Assert.Equal("Monthly", policy.GetType().GetProperty("BillingPlan")!.GetValue(policy));
    }

    [Theory]
    [InlineData("drivers")]
    [InlineData("risk-items")]
    [InlineData("activity")]
    public void ScheduleRecordId_SelectsExactRowDespiteDuplicateDisplayValues(string kind)
    {
        var id = Guid.NewGuid();
        var other = Guid.NewGuid();
        var page = new PolicyScheduleDetail { PolicyId = Guid.NewGuid(), RecordId = id, License = "same", Item = "same", Subject = "same" };
        Property(page, "Nav", new TestNavigation($"https://test.local/policies/{page.PolicyId}/{kind}"));
        Set(page, "_workspace", new PolicyServicingWorkspaceDto
        {
            Drivers = [new() { PolicyDriverId = id, LicenseNumber = "same" }, new() { PolicyDriverId = other, LicenseNumber = "same" }],
            Vehicles = [new() { PolicyVehicleId = id, Make = "same" }, new() { PolicyVehicleId = other, Make = "same" }],
            Activities = [new() { ActivityId = id, Subject = "same" }, new() { ActivityId = other, Subject = "same" }]
        });
        var rows = ScheduleRows(page);
        var row = Assert.Single(rows);
        Assert.Equal(id, row.GetType().GetProperty("Key")!.GetValue(row));
        page.RecordId = Guid.NewGuid();
        Assert.Empty(ScheduleRows(page));
        page.RecordId = null;
        Assert.Equal(2, ScheduleRows(page).Length);
    }

    [Fact]
    public void ScheduleRows_WithoutWorkspaceNeverInventRecords()
    {
        var page = new PolicyScheduleDetail();
        Assert.Empty(ScheduleRows(page));
    }

    [Fact]
    public void OpeningPersistedCommission_NavigatesWithoutAnyApiMutation()
    {
        var page = ReadyPage();
        var nav = new TestNavigation($"https://test.local/policies/{page.PolicyId}");
        Property(page, "Nav", nav);
        var commission = NewNested("CommissionRow");
        var id = Guid.NewGuid();
        commission.GetType().GetProperty("CommissionId")!.SetValue(commission, id);
        Call(page, "OpenDetails", commission);
        Assert.EndsWith($"/commissions/{id}", nav.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PolicyPaging_ReadsEveryPageBeforeReturningRecords()
    {
        var pages = new List<int>();
        var items = await LoadPages(page =>
        {
            pages.Add(page);
            return Task.FromResult<PagedResult<int>?>(new()
            {
                PageNumber = page,
                TotalCount = 405,
                Items = Enumerable.Range((page - 1) * 200, Math.Min(200, 405 - (page - 1) * 200)).ToArray()
            });
        });
        Assert.Equal(new[] { 1, 2, 3 }, pages);
        Assert.Equal(Enumerable.Range(0, 405), items);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("incomplete")]
    [InlineData("wrong-page")]
    public async Task PolicyPaging_RejectsMissingOrIncompleteResponses(string failure)
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => LoadPages(page => Task.FromResult<PagedResult<int>?>(failure switch
        {
            "missing" => null,
            "incomplete" => new() { PageNumber = page, TotalCount = 1, Items = [] },
            _ => new() { PageNumber = page + 1, TotalCount = 0, Items = [] }
        })));
        Assert.Contains("Policy records search", exception.Message, StringComparison.Ordinal);
    }

    private static Task<IReadOnlyList<int>> LoadPages(Func<int, Task<PagedResult<int>?>> loadPage)
        => (Task<IReadOnlyList<int>>)typeof(PolicyDetail).GetMethod("LoadAllPolicyPagesAsync", BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(typeof(int)).Invoke(null, [loadPage])!;

    private static object[] ScheduleRows(PolicyScheduleDetail page)
        => ((IEnumerable)page.GetType().GetProperty("Rows", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!).Cast<object>().ToArray();
    private static PolicyDetail ReadyPage()
    {
        var page = new PolicyDetail { PolicyId = Guid.NewGuid() };
        Set(page, "_loadedPolicyId", page.PolicyId);
        Set(page, "_loading", false);
        return page;
    }
    private static object MapPolicy() => typeof(PolicyDetail).GetMethod("MapPolicyRecord", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null,
        [new PolicyRegisterDto { PolicyNumber = "P1", AccountName = "Account", LineOfBusiness = "Auto", EffectiveDate = new(2026, 1, 1), ExpirationDate = new(2027, 1, 1) }])!;
    private static object NewNested(string name) => Activator.CreateInstance(typeof(PolicyDetail).GetNestedType(name, BindingFlags.NonPublic)!, true)!;
    private static void Set(object target, string name, object? value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    private static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static void Property(object target, string name, object value) => target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(target, value);
    private static object? Call(object target, string name, params object?[] args) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
    private static Task InvokeAsync(object target, string name, params object?[] args) => (Task)Call(target, name, args)!;
    private sealed class Responses(HttpStatusCode status) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }
    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation(string uri) => Initialize("https://test.local/", uri);
        protected override void NavigateToCore(string uri, bool forceLoad) => Uri = ToAbsoluteUri(uri).ToString();
    }
}
