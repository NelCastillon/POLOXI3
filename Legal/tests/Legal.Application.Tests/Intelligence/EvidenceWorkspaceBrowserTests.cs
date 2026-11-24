using System.Net;
using System.Net.Http.Json;
using Legal.Application.Features.Intelligence.Decision;
using Legal.Application.Features.Intelligence.Decision.Media;
using Legal.Web.Components.Shared;
using Legal.Web.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class EvidenceWorkspaceBrowserTests
{
    [Fact]
    public async Task DesktopAndMobileWorkspaceInteractionsUseRealBlazorComponents()
    {
        if (Environment.GetEnvironmentVariable("LEGAL_EVIDENCE_BROWSER_LOCAL") != "1") return;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseUrls("http://127.0.0.1:18769");
        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        builder.Services.AddScoped(_ => new ApiClient(new HttpClient(new OfflineEvidenceHandler()) { BaseAddress = new Uri("http://offline.test/") }));
        await using var app = builder.Build();
        app.UseStaticFiles();
        app.UseAntiforgery();
        var webRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Legal.Web/wwwroot"));
        app.MapGet("/js/{name}", (string name) => Results.File(Path.Combine(webRoot, "js", name), "text/javascript"));
        app.MapGet("/workspace.css", () => Results.File(Path.GetFullPath(Path.Combine(webRoot, "../Components/Shared/EvidenceReviewWorkspace.razor.css")), "text/css"));
        app.MapRazorComponents<BrowserRoot>().AddInteractiveServerRenderMode();
        await app.StartAsync();
        try
        {
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "msedge", Headless = true });
            var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1440, Height = 1000 } });
            var errors = new List<string>();
            page.PageError += (_, error) => errors.Add(error);
            page.Console += (_, message) => { if (message.Type == "error") errors.Add(message.Text); };
            await page.GotoAsync("http://127.0.0.1:18769/");
            await page.WaitForTimeoutAsync(1500);
            Assert.True(await page.Locator(".ew-workspace").CountAsync() > 0, $"Browser host did not render the workspace. {string.Join("; ", errors)} HTML: {await page.ContentAsync()}");
            await page.GetByRole(AriaRole.Button, new() { Name = "Review source", Exact = true }).WaitForAsync(new() { State = WaitForSelectorState.Hidden });
            await page.GetByRole(AriaRole.Button, new() { Name = "Needs review", Exact = false }).First.WaitForAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "record.txt", Exact = false }).First.ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Select passage for AI analysis", Exact = true }).ClickAsync();
            await page.GetByText("Analyze selected evidence", new() { Exact = false }).ClickAsync();
            await page.GetByLabel("Evidence analysis question").FillAsync("What does this record show?");
            await page.GetByRole(AriaRole.Button, new() { Name = "Analyze selected sources", Exact = true }).ClickAsync();
            await page.GetByText("Offline attributed analysis", new() { Exact = true }).WaitForAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Review source", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Dialog).WaitForAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Cancel", Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Proof gaps", Exact = false }).ClickAsync();
            await page.GetByText("Conflicts & proof gaps", new() { Exact = true }).WaitForAsync();
            await page.SetViewportSizeAsync(390, 844);
            await page.GetByRole(AriaRole.Button, new() { Name = "Source", Exact = true }).ClickAsync();
            Assert.True(await page.Locator(".ew-source").IsVisibleAsync());
            Assert.False(await page.Locator(".ew-list").IsVisibleAsync());
            await page.GetByRole(AriaRole.Button, new() { Name = "Details", Exact = true }).ClickAsync();
            Assert.True(await page.Locator(".ew-details").IsVisibleAsync());
            Assert.False(await page.Locator(".ew-source").IsVisibleAsync());
            var overflow = await page.EvaluateAsync<bool>("document.documentElement.scrollWidth > window.innerWidth + 2");
            Assert.False(overflow);
        }
        finally { await app.StopAsync(); }
    }

    [Route("/")]
    public sealed class BrowserPage : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenComponent<EvidenceReviewWorkspace>(0); b.AddAttribute(1, "MatterId", OfflineEvidenceHandler.Matter); b.CloseComponent();
        }
    }
    public sealed class BrowserRoot : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenElement(0, "html"); b.OpenElement(1, "head"); b.AddMarkupContent(2, "<meta name='viewport' content='width=device-width,initial-scale=1'><base href='/'><link rel='stylesheet' href='/workspace.css'>"); b.CloseElement();
            b.OpenElement(3, "body"); b.OpenComponent<BrowserRoutes>(4);
            b.AddComponentRenderMode(new Microsoft.AspNetCore.Components.Web.InteractiveServerRenderMode(false)); b.CloseComponent(); b.AddMarkupContent(7, "<script src='/_framework/blazor.web.js'></script>"); b.CloseElement(); b.CloseElement();
        }
    }
    public sealed class BrowserRoutes : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenComponent<Microsoft.AspNetCore.Components.Routing.Router>(0); b.AddAttribute(1, "AppAssembly", typeof(BrowserPage).Assembly);
            b.AddAttribute(2, "Found", (RenderFragment<RouteData>)(route => rb => { rb.OpenComponent<Microsoft.AspNetCore.Components.RouteView>(0); rb.AddAttribute(1, "RouteData", route); rb.CloseComponent(); }));
            b.CloseComponent();
        }
    }
    private sealed class OfflineEvidenceHandler : HttpMessageHandler
    {
        public static readonly Guid Matter = Guid.NewGuid();
        private static readonly Guid Document = Guid.NewGuid(), Version = Guid.NewGuid(), Passage = Guid.NewGuid();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            object value;
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/assets")) value = Array.Empty<MediaAsset>();
            else if (path.EndsWith("/passages")) value = new[] { new LegalDocumentPassageDto(Passage, Version, null, null, 1, "Patient denies pain.", "NATIVE_TEXT", 1, null, "{}", "PROPOSED") };
            else if (path.EndsWith("/analysis")) value = new EvidenceAnalysisResult([new("Offline attributed analysis", [new(Passage, "Patient denies pain.")])], [], [new(Passage, Version, "record.txt", new string('a', 64), null, null, "Patient denies pain.")], "offline");
            else value = new EvidenceWorkspaceDto(Matter,
                [new("VIEW", "ALL", "All Evidence", null, null, 10, false), new("VIEW", "REVIEW", "Review Queue", null, null, 20, true), new("VIEW", "CONFLICT", "Conflicts & Gaps", null, null, 30, false), new("FILTER", "REVIEW", "Needs review", null, null, 10, false), new("FILTER", "GAP", "Proof gaps", null, null, 20, false)], [],
                [new(Document, Matter, "record.txt", "text/plain", "PROCESSED", null, null, DateTime.UtcNow, [new(Version, 1, new string('a', 64), "test", 20, "CLEAN", "PROCESSED", null, null, null, DateTime.UtcNow)])], [], new(Matter, 1, [], [], []), [], [], [], [], [], [], []);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(value, value.GetType()) });
        }
    }
}
