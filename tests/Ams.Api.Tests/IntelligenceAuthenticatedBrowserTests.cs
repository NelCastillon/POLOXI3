using Microsoft.Playwright;
using Xunit;

namespace Ams.Api.Tests;

public sealed class IntelligenceAuthenticatedBrowserTests
{
    [AuthenticatedIntelligenceTheory]
    [InlineData("/intelligence", "Intelligence Dashboard")]
    [InlineData("/intelligence/platform", "AgencyBinder Platform Architecture")]
    [InlineData("/intelligence/reasoning", "Explainable Operational Guidance")]
    [InlineData("/intelligence/search", "Search Intelligence")]
    [InlineData("/intelligence/search/poloxi", "Intelligent Search Using POLOXI")]
    [InlineData("/intelligence/search/poloxi_wide", "Intelligent Search Wide Using POLOXI Engine")]
    [InlineData("/intelligence/discovery", "Relationship & Similarity Explorer")]
    [InlineData("/intelligence/findings", "Risk, Compliance & Explainability Findings")]
    [InlineData("/intelligence/business", "Operational Intelligence Signals")]
    [InlineData("/intelligence/recommendations", "Recommendation Center")]
    [InlineData("/intelligence/review", "AI Review Queue")]
    [InlineData("/intelligence/executions", "AI Execution Center")]
    [InlineData("/intelligence/evaluations", "AI Evaluation Platform")]
    [InlineData("/intelligence/configuration", "AI Configuration Center")]
    [InlineData("/intelligence/search-matching/settings", "Search & Matching Settings")]
    [InlineData("/intelligence/governance", "Engine Policy & Safety Center")]
    public async Task AuthorizedRouteRendersInBothThemesWithoutHorizontalPageOverflow(string route, string title)
    {
        var origin = new Uri(Environment.GetEnvironmentVariable("AMS_BROWSER_BASE_URL")!);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
        await using var context = await browser.NewContextAsync(new()
        {
            StorageStatePath = Environment.GetEnvironmentVariable("AMS_BROWSER_STORAGE_STATE")
        });
        var page = await context.NewPageAsync();
        var errors = new List<string>();
        page.PageError += (_, error) => errors.Add(error);
        var destination = new Uri(origin, route);

        foreach (var theme in new[] { "light", "dark" })
        {
            await context.AddCookiesAsync([new Cookie { Name = "ams-theme", Value = theme, Url = origin.GetLeftPart(UriPartial.Authority) + "/" }]);
            foreach (var width in new[] { 1440, 390 })
            {
                await page.SetViewportSizeAsync(width, 900);
                await page.GotoAsync(destination.AbsoluteUri);
                Assert.Equal(route, new Uri(page.Url).AbsolutePath);
                await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", theme);
                var workspace = page.Locator(".intel-shell");
                await Assertions.Expect(workspace.GetByRole(AriaRole.Heading, new() { Name = title, Exact = true })).ToBeVisibleAsync();
                await Assertions.Expect(workspace.Locator(".intel-workspace-nav")).ToBeVisibleAsync();
                await Assertions.Expect(page.Locator("#blazor-error-ui:visible, .intel-content .intel-error:visible, .intel-content .alert-danger:visible")).ToHaveCountAsync(0);
                var overflow = await page.EvaluateAsync<int>("document.documentElement.scrollWidth - document.documentElement.clientWidth");
                Assert.True(overflow <= 1, $"{route} overflows by {overflow}px at {width}px in {theme} mode.");
                Assert.Empty(errors);
            }
        }
    }

    private sealed class AuthenticatedIntelligenceTheoryAttribute : TheoryAttribute
    {
        public AuthenticatedIntelligenceTheoryAttribute()
        {
            var state = Environment.GetEnvironmentVariable("AMS_BROWSER_STORAGE_STATE");
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AMS_BROWSER_BASE_URL")) || string.IsNullOrWhiteSpace(state) || !File.Exists(state))
                Skip = "Requires a running Web host, Playwright Chromium, and authenticated storage state with access to all Intelligence routes.";
        }
    }
}
