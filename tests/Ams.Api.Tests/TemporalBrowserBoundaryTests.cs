using Microsoft.Playwright;
using Xunit;

namespace Ams.Api.Tests;

public sealed class TemporalBrowserBoundaryTests
{
    [BrowserTheory]
    [InlineData("America/New_York")]
    [InlineData("Asia/Manila")]
    public async Task UnauthenticatedPortal_DoesNotExposeAccountSettings(string browserTimeZone)
    {
        var baseUrl = Environment.GetEnvironmentVariable("AMS_BROWSER_BASE_URL")
            ?? throw new InvalidOperationException("Set AMS_BROWSER_BASE_URL to a running Web host for browser boundary tests.");
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
        await using var context = await browser.NewContextAsync(new() { TimezoneId = browserTimeZone, IgnoreHTTPSErrors = true });
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{baseUrl.TrimEnd('/')}/portal/my-account");
        await page.WaitForURLAsync("**/login**", new() { Timeout = 30000 });
        Assert.Contains("/login", page.Url);
        var blazor = await context.APIRequest.GetAsync($"{baseUrl.TrimEnd('/')}/_framework/blazor.web.js");
        Assert.True(blazor.Ok, $"Blazor script returned {blazor.Status}.");
        Assert.Equal(0, await page.GetByText("Portal default timezone", new() { Exact = true }).CountAsync());
        Assert.Equal(browserTimeZone, await page.EvaluateAsync<string>("Intl.DateTimeFormat().resolvedOptions().timeZone"));
    }

    private sealed class BrowserTheoryAttribute : TheoryAttribute
    {
        public BrowserTheoryAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AMS_BROWSER_BASE_URL")))
                Skip = "Requires AMS_BROWSER_BASE_URL and installed Playwright Chromium.";
        }
    }
}
