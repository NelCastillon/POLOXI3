using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Ams.Web.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Xunit;

namespace Ams.Application.Tests;

public sealed class CommunicationBrowserTests
{
    private sealed class IsolatedApi : HttpMessageHandler
    {
        public Guid Tenant { get; } = Guid.NewGuid();
        public Guid Thread { get; } = Guid.NewGuid();
        public Guid Carrier { get; } = Guid.NewGuid();
        public ConcurrentQueue<string> Unexpected { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            var thread = new { threadId=Thread, tenantId=Tenant, accountName="Browser fixture", subject="Fixture conversation", channel="Email", status="Open", isRead=true, lastActivityAt=DateTime.UtcNow, messages=Array.Empty<object>() };
            object? data = request.Method != HttpMethod.Get ? null : path switch
            {
                "/api/carriers/portal" => new Ams.Application.Features.Carriers.CarrierPortalReport(
                    [new(Carrier,"Test market","Agency",true,1,1,0,0,null,1,0,0,0)], [new("Portal","Carrier portal")],[],0,0,0,1),
                _ when path==$"/api/carriers/portal/{Carrier}/events" => Array.Empty<object>(),
                "/api/submissions/quotes/register" => new[] { new { quoteId=Guid.NewGuid(),submissionId=Thread,submissionNumber="Test submission",carrierId=Carrier,carrierName="Test market",quoteNumber="Q-1",status="Received",annualPremium=1250m,accountName="Test account",effectiveDate=DateTime.UtcNow,expiresDateUtc=DateTime.UtcNow.AddDays(10) } },
                "/api/messages" => new[] { thread },
                _ when path == $"/api/messages/{Thread}" => thread,
                "/api/communications/directory" => new { choices=new[] { new { kind="Actor",label="Test operator" } } },
                "/api/communications/campaigns" or "/api/communications/appointments" or "/api/communications/outreach" or "/api/notifications" => new { items=Array.Empty<object>(),totalCount=0,pageNumber=1,pageSize=100 },
                "/api/commtemplates" or "/api/submissions/proposal-deliveries/monitor" => Array.Empty<object>(),
                "/api/time-context/options" => Array.Empty<string>(),
                _ when path == $"/api/communications/directory/threads/{Thread}" => Array.Empty<object>(),
                _ => null
            };
            if (data is null) Unexpected.Enqueue($"{request.Method} {path}");
            return Task.FromResult(new HttpResponseMessage(data is null ? HttpStatusCode.Forbidden : HttpStatusCode.OK) { Content=JsonContent.Create(data ?? new object()) });
        }
    }

    [Fact]
    public async Task AuthenticatedRoutes_InteractiveAtDesktopAndPhoneWidths()
    {
        var api = new IsolatedApi();
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("tenant_id",api.Tenant.ToString()), new Claim(ClaimTypes.NameIdentifier,Guid.NewGuid().ToString()), new Claim(ClaimTypes.Name,"Test operator"), new Claim(ClaimTypes.Role,"TENANT_ADMIN") }, "Isolated"));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName=typeof(CommunicationTestHost).Assembly.GetName().Name });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.WebHost.UseStaticWebAssets();
        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        builder.Services.AddAuthorization();
        builder.Services.AddCascadingAuthenticationState();
        builder.Services.AddScoped<CurrentUserContext>();
        builder.Services.AddScoped<BreadcrumbService>();
        builder.Services.AddScoped<ConfirmationDialogService>();
        builder.Services.AddScoped<EnterpriseTimeDisplay>();
        builder.Services.AddScoped(_ => new ApiClient(new HttpClient(api,false) { BaseAddress=new Uri("http://isolated.invalid/") }));
        await using var app = builder.Build();
        app.Use(async (ctx,next) =>
        {
            var path = ctx.Request.Path;
            if (path.Value is not ("/tenant/carriers/portals" or "/integrations/carriers" or "/quotes/rating-results") && !path.StartsWithSegments("/communications") && !path.StartsWithSegments("/_blazor") &&
                !path.StartsWithSegments("/_framework") && !path.StartsWithSegments("/css") && path.Value != "/Ams.Web.styles.css")
            {
                ctx.Response.StatusCode = 404;
                return;
            }
            ctx.User=user;
            await next();
        });
        app.UseAntiforgery();
        app.MapStaticAssets();
        app.MapRazorComponents<CommunicationTestHost>().AddInteractiveServerRenderMode();
        await app.StartAsync();
        try
        {
            var origin = app.Urls.Single();
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless=true });
            var routes = new Dictionary<string,string?> { [""]=null, ["/inbox"]="Compose", ["/templates"]="New Template", ["/campaigns"]="New Campaign", ["/campaigns2"]="New Campaign", ["/appointments"]="Schedule Appointment", ["/outreach"]="New Outreach", ["/outreachs"]="New Outreach", ["/notifications"]="New Notification", ["/proposal-deliveries"]=null, [$"/thread/{api.Thread}"]=null };
            foreach (var width in new[] { 1440,390 })
            {
                var page = await browser.NewPageAsync(new() { ViewportSize=new() { Width=width,Height=900 } });
                page.SetDefaultTimeout(6000);
                await page.RouteAsync("**/*", r => r.Request.Url.StartsWith(origin+"/",StringComparison.Ordinal) ? r.ContinueAsync() : r.AbortAsync());
                var errors = new ConcurrentQueue<string>();
                page.PageError += (_,error) => errors.Enqueue(error);
                page.Response += (_,r) => { if (r.Status >= 400 && !r.Url.EndsWith("favicon.ico")) errors.Enqueue($"{r.Status} {r.Url}"); };
                page.Console += (_,msg) => { if (msg.Type=="error" && msg.Text.Contains("circuit")) errors.Enqueue(msg.Text); };
                foreach (var (suffix,create) in routes)
                {
                    var url = origin+"/communications"+suffix;
                    var response = await page.GotoAsync(url);
                    Assert.True(response?.Ok==true,$"{url}: {response?.Status}");
                    try { await page.Locator("nav.communication-nav").WaitForAsync(); }
                    catch (TimeoutException ex) { throw new InvalidOperationException($"{url}: {string.Join(';',errors)} {await page.Locator("body").InnerTextAsync()}",ex); }
                    Assert.True(api.Unexpected.IsEmpty,string.Join(",",api.Unexpected));
                    Assert.True(errors.IsEmpty,string.Join(",",errors));
                    var alerts = await page.Locator(".alert-danger:visible").AllTextContentsAsync();
                    Assert.True(alerts.Count==0,$"{suffix}: {string.Join(';',alerts)}");
                    Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth + 1"),$"Overflow: {url} at {width}");
                    var metrics = page.Locator(".metrics button:visible, [class*='kpi-strip'] button:visible");
                    var count = await metrics.CountAsync();
                    if (!suffix.StartsWith("/thread")) Assert.True(count>0,$"Missing filters {url}");
                    for (int i=0; i<count; i++)
                    {
                        var metric = metrics.Nth(i);
                        await metric.ClickAsync();
                        if (suffix=="") await Assertions.Expect(metric).ToHaveAttributeAsync("aria-pressed","true");
                    }
                    if (suffix=="")
                    {
                        await metrics.First.ClickAsync();
                        await page.GetByLabel("Search conversations").FillAsync("unmatched");
                        await Assertions.Expect(page.Locator(".conversation")).ToHaveCountAsync(0);
                        await page.GetByLabel("Search conversations").FillAsync("Fixture");
                        await Assertions.Expect(page.Locator(".conversation")).ToHaveCountAsync(1);
                    }
                    if (create is not null)
                    {
                        await page.GetByRole(AriaRole.Button,new() { Name=create, Exact=true }).First.ClickAsync();
                        var form = page.Locator("[role=dialog]:visible, form:visible").Last;
                        await form.WaitForAsync();
                        await page.GetByRole(AriaRole.Button,new() { Name=suffix=="/inbox" ? "Discard" : "Cancel", Exact=true }).Last.ClickAsync();
                        await Assertions.Expect(form).ToBeHiddenAsync();
                    }
                    Assert.True(errors.IsEmpty,string.Join(",",errors));
                    Assert.True(api.Unexpected.IsEmpty,string.Join(",",api.Unexpected));
                }
                foreach (var route in new[] { "/tenant/carriers/portals", "/integrations/carriers", "/quotes/rating-results" })
                {
                    await page.GotoAsync(origin+route);
                    if (route=="/quotes/rating-results")
                    {
                        await Assertions.Expect(page.Locator(".offer")).ToHaveCountAsync(1);
                        await page.GetByLabel("Find quotes").FillAsync("no such carrier");
                        await Assertions.Expect(page.Locator(".offer")).ToHaveCountAsync(0);
                        await page.GetByLabel("Find quotes").FillAsync("Test market");
                        await Assertions.Expect(page.Locator(".offer")).ToHaveCountAsync(1);
                        var csv = await page.GetByText("Export visible CSV").GetAttributeAsync("href");
                        Assert.Contains("Q-1",System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(csv!.Split(',')[1])));
                        await page.GotoAsync($"{origin}{route}?submissionId={api.Thread}&carrierId={api.Carrier}");
                        await Assertions.Expect(page.Locator(".offer")).ToContainTextAsync("No verified request link");
                        await page.GotoAsync($"{origin}{route}?submissionId={api.Thread}&carrierId={Guid.NewGuid()}");
                        await page.GetByText("No matching returned quotes",new() { Exact=false }).WaitForAsync();
                        await Assertions.Expect(page.Locator(".offer")).ToHaveCountAsync(0);
                        await page.GetByText("View all recorded quotes").ClickAsync();
                        await Assertions.Expect(page.Locator(".offer")).ToHaveCountAsync(1);
                    }
                    else
                    {
                        await page.GetByText("Verified links",new() {Exact=true}).ClickAsync();
                        await Assertions.Expect(page.Locator(".entry")).ToHaveCountAsync(0);
                        await page.GetByText("Reset",new() {Exact=true}).ClickAsync();
                        await page.GetByText("Request link",new() {Exact=true}).ClickAsync();
                        await page.Locator("#dest-kind").SelectOptionAsync("Portal");
                        await page.GetByText("Cancel",new() {Exact=true}).ClickAsync();
                        await Assertions.Expect(page.Locator("#dest-kind")).ToHaveCountAsync(0);
                        await page.GetByText("View latest 50 events").ClickAsync();
                        await Assertions.Expect(page.GetByText("No linked submission events.")).ToBeVisibleAsync();
                    }
                    Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth + 1"),$"Overflow {route} at {width}");
                    Assert.True(errors.IsEmpty,string.Join(",",errors));
                    Assert.True(api.Unexpected.IsEmpty,string.Join(",",api.Unexpected));
                }
                await page.CloseAsync();
            }
        }
        finally { await app.StopAsync(); }
    }
}