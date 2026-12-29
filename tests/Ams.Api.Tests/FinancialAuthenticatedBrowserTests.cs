using Microsoft.Playwright;
using Xunit;

namespace Ams.Api.Tests;

public sealed class FinancialAuthenticatedBrowserTests
{
    [AuthenticatedBrowserTheory]
    [InlineData("/billing/invoices")]
    [InlineData("/billing/payments")]
    [InlineData("/billing/payment-experience")]
    [InlineData("/finance/ap-invoices")]
    [InlineData("/finance/ap-payments")]
    [InlineData("/finance/journalentries")]
    public async Task AuthenticatedRegister_RefreshAndFiltersRemainUsable(string route)
    {
        var baseUrl = Environment.GetEnvironmentVariable("AMS_BROWSER_BASE_URL")!;
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
        await using var context = await browser.NewContextAsync(new() { StorageStatePath = Environment.GetEnvironmentVariable("AMS_BROWSER_STORAGE_STATE"), IgnoreHTTPSErrors = true });
        var page = await context.NewPageAsync();
        var errors = new List<string>();
        page.PageError += (_, error) => errors.Add(error);
        await page.GotoAsync($"{baseUrl.TrimEnd('/')}{route}");
        await page.GetByRole(AriaRole.Heading, new() { Level = 1 }).WaitForAsync();
        Assert.DoesNotContain("/login", page.Url);
        var refresh = page.GetByRole(AriaRole.Button, new() { Name = "Refresh", Exact = true });
        Assert.Equal(1, await refresh.CountAsync());
        await refresh.ClickAsync();
        await Assertions.Expect(refresh).ToBeEnabledAsync();
        var cards = page.Locator("button[class*='kpi-card']");
        var count = await cards.CountAsync();
        for (var i = 0; i < count; i++) await cards.Nth(i).ClickAsync();
        Assert.Empty(errors);
        Assert.Equal(0, await page.Locator("#blazor-error-ui:visible").CountAsync());
        Assert.Equal(0, await page.Locator("[role='alert'].alert-danger:visible").CountAsync());
    }

    private sealed class AuthenticatedBrowserTheoryAttribute : TheoryAttribute
    {
        public AuthenticatedBrowserTheoryAttribute()
        {
            var state = Environment.GetEnvironmentVariable("AMS_BROWSER_STORAGE_STATE");
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AMS_BROWSER_BASE_URL")) || string.IsNullOrWhiteSpace(state) || !File.Exists(state))
                Skip = "Requires a running Web host and a genuine authenticated Playwright storage-state file via AMS_BROWSER_BASE_URL and AMS_BROWSER_STORAGE_STATE. Financial mutations are not executed.";
        }
    }
}
