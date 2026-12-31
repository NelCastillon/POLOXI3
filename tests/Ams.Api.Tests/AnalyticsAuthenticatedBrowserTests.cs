using Microsoft.Playwright;
using Xunit;

namespace Ams.Api.Tests;

public sealed class AnalyticsAuthenticatedBrowserTests
{
    [AuthenticatedAnalyticsTheory]
    [InlineData("/analytics/reports", "Reports Library")]
    [InlineData("/analytics/submissions", "Submission Activity")]
    [InlineData("/analytics/quotes", "Quote Turnaround")]
    [InlineData("/analytics/binding", "Bind Tracking")]
    [InlineData("/analytics/invoices", "Outstanding Invoices")]
    [InlineData("/analytics/service", "Servicing Analytics")]
    [InlineData("/analytics/builder", "Dashboard Builder")]
    [InlineData("/analytics/claims", "Claims Analytics")]
    [InlineData("/analytics/finance", "Finance Analytics")]
    [InlineData("/analytics/marketing", "Marketing Analytics")]
    [InlineData("/analytics/producers", "Producer Analytics")]
    [InlineData("/analytics/commissions", "Commission Analytics")]
    [InlineData("/analytics/dashboards", "Dashboard Builder")]
    [InlineData("/analytics/sales", "Sales Analytics")]
    [InlineData("/analytics/policies", "Policy Analytics")]
    [InlineData("/analytics/retention", "Retention Analytics")]
    public async Task AuthenticatedAnalyticsPageCanRefresh(string route, string title)
    {
        var baseUrl = Environment.GetEnvironmentVariable("AMS_BROWSER_BASE_URL")!;
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
        await using var context = await browser.NewContextAsync(new()
        {
            StorageStatePath = Environment.GetEnvironmentVariable("AMS_BROWSER_STORAGE_STATE")
        });
        var page = await context.NewPageAsync();
        var errors = new List<string>();
        page.PageError += (_, error) => errors.Add(error);
        await page.GotoAsync($"{baseUrl.TrimEnd('/')}{route}");
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = title, Exact = true }).First).ToBeVisibleAsync();
        Assert.Equal(route, new Uri(page.Url).AbsolutePath);

        var refresh = page.GetByRole(AriaRole.Button, new() { Name = "Refresh", Exact = true });
        await refresh.ClickAsync();
        await Assertions.Expect(refresh).ToBeEnabledAsync();
        await Assertions.Expect(page.Locator("#blazor-error-ui:visible, [role='alert'].alert-danger:visible")).ToHaveCountAsync(0);
        Assert.Empty(errors);
    }

    private sealed class AuthenticatedAnalyticsTheoryAttribute : TheoryAttribute
    {
        public AuthenticatedAnalyticsTheoryAttribute()
        {
            var state = Environment.GetEnvironmentVariable("AMS_BROWSER_STORAGE_STATE");
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AMS_BROWSER_BASE_URL")) || string.IsNullOrWhiteSpace(state) || !File.Exists(state))
                Skip = "Requires a running Web host, Playwright Chromium, and authenticated storage state via AMS_BROWSER_BASE_URL and AMS_BROWSER_STORAGE_STATE.";
        }
    }
}
