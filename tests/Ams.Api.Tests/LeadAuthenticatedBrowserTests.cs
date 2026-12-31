using Microsoft.Playwright;
using Xunit;

namespace Ams.Api.Tests;

public sealed class LeadAuthenticatedBrowserTests
{
    private sealed class InteractiveFactAttribute : FactAttribute
    {
        public InteractiveFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("AMS_LEAD_BROWSER_INTERACTIVE") != "1")
                Skip = "Set AMS_LEAD_BROWSER_INTERACTIVE=1 and sign in normally in the local browser. No account state is saved.";
        }
    }

    [InteractiveFact]
    public async Task LeadRegisters_FilterAndValidateWithoutSaving()
    {
        var origin = new Uri(Environment.GetEnvironmentVariable("AMS_BROWSER_BASE_URL") ?? "https://localhost:7061");
        Assert.True(origin.IsLoopback && origin.Scheme == Uri.UriSchemeHttps);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = false });
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var errors = new List<string>();
        page.PageError += (_, error) => errors.Add(error);
        string Url(string route) => new Uri(origin, route).AbsoluteUri;
        await page.GotoAsync(Url("/login"));
        await page.WaitForURLAsync(url => url.StartsWith(origin.GetLeftPart(UriPartial.Authority) + "/", StringComparison.OrdinalIgnoreCase)
            && !new Uri(url).AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase), new() { Timeout = 180000 });
        foreach (var route in new[] { "/crm/leads", "/crm/leads/assignment", "/crm/leads/scoring", "/crm/leads/engagement-factors", "/crm/leads/duplicates", "/crm/lead-activities", "/crm/leads/all", "/crm/leads/follow-up" })
        {
            await page.GotoAsync(Url(route));
            var cards = page.Locator("button[class*='kpi-card']");
            await Assertions.Expect(cards.First).ToBeVisibleAsync();
            Assert.Equal(route, new Uri(page.Url).AbsolutePath);
            if (route == "/crm/leads/all")
            {
                await Assertions.Expect(page.Locator(".ldir-loading")).ToHaveCountAsync(0);
                var directory = page.Locator("button.ldir-kpi-card");
                var count = await directory.CountAsync();
                Assert.True(count >= 2);
                for (var i = 0; i < count; i++)
                {
                    var card = directory.Nth(i);
                    var expected = int.Parse(await card.Locator(".ldir-kpi-val").InnerTextAsync());
                    await card.ClickAsync();
                    await Assertions.Expect(card).ToHaveAttributeAsync("aria-pressed", "true");
                    await Assertions.Expect(page.Locator("tbody tr:has(.ldir-stage)")).ToHaveCountAsync(expected);
                }
            }
            else if (route == "/crm/leads/follow-up")
            {
                await Assertions.Expect(cards).ToHaveCountAsync(5);
                for (var i = 0; i < 5; i++)
                {
                    await cards.Nth(i).ClickAsync();
                    await Assertions.Expect(cards.Nth(i)).ToHaveClassAsync(new System.Text.RegularExpressions.Regex(@"\blf-kpi-card-active\b"));
                }
                await page.GetByTitle("Schedule follow-up", new() { Exact = true }).First.ClickAsync();
                var dialog = page.Locator(".lf-followup-modal");
                await Assertions.Expect(dialog).ToBeVisibleAsync();
                await dialog.Locator("#duration").FillAsync("1441");
                await dialog.Locator("button[type=submit]").ClickAsync();
                await Assertions.Expect(dialog.Locator(".lf-field:has(#duration) .text-danger").First).ToBeVisibleAsync();
                await page.Locator(".lf-modal-backdrop").ClickAsync(new() { Position = new() { X = 2, Y = 2 } });
                await Assertions.Expect(dialog).ToBeVisibleAsync();
                await dialog.GetByRole(AriaRole.Button, new() { Name = "Cancel", Exact = true }).ClickAsync();
                await Assertions.Expect(dialog).ToHaveCountAsync(0);
            }
            else
            {
                await cards.First.ClickAsync();
            }
            await Assertions.Expect(page.Locator("#blazor-error-ui:visible,.alert-danger:visible,[class*='error-banner']:visible")).ToHaveCountAsync(0);
        }
        await page.GotoAsync(Url("/accounts"));
        var revenue = page.Locator("button.acc-kpi-card").Filter(new() { HasText = "Annual Revenue" });
        await revenue.ClickAsync();
        await Assertions.Expect(revenue).ToHaveClassAsync(new System.Text.RegularExpressions.Regex(@"\bacc-kpi-card-active\b"));
        await Assertions.Expect(page.Locator("button.acc-kpi-card-active")).ToHaveCountAsync(1);

        await page.GotoAsync(Url("/contacts"));
        await page.GetByRole(AriaRole.Button, new() { Name = "New Contact", Exact = true }).First.ClickAsync();
        var backdrop = page.Locator(".mt-modal-backdrop");
        await backdrop.ClickAsync(new() { Position = new() { X = 2, Y = 2 } });
        await Assertions.Expect(backdrop).ToBeVisibleAsync();
        await backdrop.GetByRole(AriaRole.Button, new() { Name = "Cancel", Exact = true }).ClickAsync();
        await Assertions.Expect(backdrop).ToHaveCountAsync(0);

        foreach (var (route, prefix) in new[] { ("/crm/opportunities/board", "opb"), ("/crm/opportunities/pipeline", "opl"), ("/crm/opportunities", "op") })
        {
            await page.GotoAsync(Url(route));
            var open = page.Locator($"button.{prefix}-kpi-card").Nth(1);
            await open.ClickAsync();
            await Assertions.Expect(open).ToHaveClassAsync(new System.Text.RegularExpressions.Regex($@"\b{prefix}-kpi-card-active\b"));
            await Assertions.Expect(page.Locator("#blazor-error-ui:visible,.alert-danger:visible,[class*='error-banner']:visible")).ToHaveCountAsync(0);
        }
        await page.GetByRole(AriaRole.Button, new() { Name = "New Opportunity", Exact = true }).First.ClickAsync();
        await Assertions.Expect(page).ToHaveURLAsync(Url("/crm/opportunities/new"));
        await Assertions.Expect(page.Locator(".opn-kpi-strip")).ToBeVisibleAsync();
        Assert.Empty(errors);
    }
}
