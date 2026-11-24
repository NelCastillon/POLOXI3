using Legal.Web.Services;
using Legal.Web.Services.Clio;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddScoped<BreadcrumbService>();
// Circuit-scoped working memory so the Personal Injury Decision 2 Overview can
// restore its last candidate result after navigating into Full Analysis and back.
builder.Services.AddScoped<DecisionOverviewStateCache>();

// Bridges the active Blazor circuit's services to the ApiClient message handler
// pipeline so AuthRedirectHandler can reach the initialized NavigationManager.
builder.Services.AddScoped<CircuitServicesAccessor>();
builder.Services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler, CircuitServicesAccessorHandler>();

builder.Services.AddHttpContextAccessor();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthorization();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.LogoutPath = "/auth/logout";
        options.AccessDeniedPath = "/login";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Cookie.Name = "judz.auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
    });

builder.Services.AddTransient<ActingUserHandler>();
builder.Services.AddTransient<AuthRedirectHandler>();
builder.Services.AddHttpClient<ApiClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Api:BaseUrl"] ?? "https://localhost:7251/");
    // 100-second HttpClient default; the pipeline governs its own budgets via AI.Legal_FeaturePolicy.
    client.Timeout = TimeSpan.FromMinutes(30);
})
    .AddHttpMessageHandler<ActingUserHandler>()
    // Any 401/403 from the API redirects the user to /login from every page.
    .AddHttpMessageHandler<AuthRedirectHandler>();

// ── Clio Manage OAuth (authorization-code) ──────────────────────────────────
// ClientId/ClientSecret come from User Secrets or environment variables, never
// appsettings.json. The token is held in-memory only for the hackathon demo.
builder.Services.Configure<ClioOptions>(builder.Configuration.GetSection(ClioOptions.SectionName));
builder.Services.AddSingleton<ClioTokenStore>();
builder.Services.AddSingleton<ClioMatterMap>();
builder.Services.AddHttpClient("Clio");
// Strictly read-only Clio Manage API v4 client (GET only) for matter discovery.
builder.Services.AddHttpClient<IClioReadOnlyClient, ClioReadOnlyClient>(client =>
{
    client.BaseAddress = new Uri("https://app.clio.com/api/v4/");
    client.Timeout = TimeSpan.FromSeconds(60);
});

// Case + Decision Command Center read-model composer (read-only; composes existing read models).
builder.Services.AddSingleton<Legal.Web.Services.CommandCenter.CommandCenterSnapshotCache>();
builder.Services.AddScoped<Legal.Web.Services.CommandCenter.CaseCommandCenterViewService>();
// Circuit-scoped memory of the matter the user is currently working with, so the static top-nav
// Case Command Center link can restore it instead of dropping to the empty "Open a Matter" state.
builder.Services.AddScoped<Legal.Web.Services.CommandCenter.ActiveMatterContext>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseDefaultFiles();
// Ensure ES modules (.mjs) — e.g. the vendored pdf.js build under wwwroot/lib/pdfjs — are
// served with the JavaScript MIME type; otherwise the browser refuses the dynamic import.
var contentTypeProvider = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
contentTypeProvider.Mappings[".mjs"] = "text/javascript";
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = contentTypeProvider });
app.UseAntiforgery();
app.UseAuthentication();
app.UseAuthorization();

// ── Server-side auth endpoints ───────────────────────────────────────────────
// Login runs as a plain request so a cookie can be written before the response
// starts (interactive components cannot call HttpContext.SignInAsync safely).
app.MapPost("/auth/login", async (HttpContext http, ApiClient apiClient) =>
{
    var form = await http.Request.ReadFormAsync();
    var email = form["email"].ToString().Trim();
    var password = form["password"].ToString();

    AuthResult login;
    try
    {
        login = await apiClient.LoginAsync(new Legal.Application.Features.Saas.LoginRequest(email, password));
    }
    catch (HttpRequestException)
    {
        // The API host is unreachable (e.g. still starting up or refusing connections).
        // Surface a friendly "service warming up" state on the login page with a loading
        // glass instead of crashing with an unhandled SocketException/HttpRequestException.
        return Results.Redirect($"/login?warming=1&email={Uri.EscapeDataString(email)}");
    }
    catch (TaskCanceledException)
    {
        return Results.Redirect($"/login?warming=1&email={Uri.EscapeDataString(email)}");
    }

    if (!login.Succeeded)
    {
        if (login.RequiresVerification)
            return Results.Redirect($"/verify-email?email={Uri.EscapeDataString(email)}");
        var message = Uri.EscapeDataString(login.Message ?? "Invalid credentials.");
        return Results.Redirect($"/login?error={message}&email={Uri.EscapeDataString(email)}");
    }

    if (login.UserId is not { } userId || userId == Guid.Empty)
        return Results.Redirect("/login?error=Sign%20in%20failed.");

    var claims = new List<Claim>
    {
        new(ClaimTypes.NameIdentifier, userId.ToString()),
        new("sub", userId.ToString()),
        new(ClaimTypes.Name, string.IsNullOrWhiteSpace(login.DisplayName) ? email : login.DisplayName!)
    };
    if (!string.IsNullOrWhiteSpace(login.Email))
        claims.Add(new Claim(ClaimTypes.Email, login.Email!));
    if (login.TenantId is { } tenantId && tenantId != Guid.Empty)
        claims.Add(new Claim("tenant_id", tenantId.ToString()));
    // Persist the user's tenant role so role-gated UI (e.g. the Administration
    // menu) can distinguish SUPERADMIN / ADMIN from OWNER / MEMBER, which the
    // permission claims alone cannot express.
    if (!string.IsNullOrWhiteSpace(login.RoleCode))
        claims.Add(new Claim(ClaimTypes.Role, login.RoleCode!));
    // Persist the user's real, role-derived permissions so the API can enforce
    // per-capability access on forwarded claims instead of an open dev bypass.
    if (login.Permissions is { Count: > 0 } permissions)
        foreach (var permission in permissions)
            claims.Add(new Claim("permission", permission));

    var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    return Results.Redirect("/legal/matters");
});

app.MapPost("/auth/logout", async (HttpContext http) =>
{
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login");
});

// ── Same-origin document content proxy ───────────────────────────────────────────
// Streams an authorized document original from the API through the Web host so browser
// viewers (pdf.js fetch, <object>) request it same-origin and avoid cross-origin/CORS
// failures. The authenticated cookie is present on this request; ActingUserHandler
// forwards the caller's signed identity to the API. Range headers are forwarded so the
// viewer can stream large PDFs.
app.MapGet("/documents/versions/{documentVersionId:guid}/content",
    async (Guid documentVersionId, HttpContext http, ApiClient apiClient, ILoggerFactory loggerFactory, CancellationToken cancellationToken) =>
{
    var logger = loggerFactory.CreateLogger("DocumentContentProxy");
    var range = http.Request.Headers.Range.ToString();
    using var upstream = await apiClient.GetLegalDocumentVersionContentResponseAsync(
        documentVersionId, string.IsNullOrWhiteSpace(range) ? null : range, cancellationToken);

    http.Response.StatusCode = (int)upstream.StatusCode;
    if (!upstream.IsSuccessStatusCode)
    {
        var body = await upstream.Content.ReadAsStringAsync(cancellationToken);
        logger.LogWarning(
            "Document content proxy: API returned {StatusCode} for version {DocumentVersionId}. Body: {Body}",
            (int)upstream.StatusCode, documentVersionId, body);
        return;
    }

    http.Response.ContentType = upstream.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
    if (upstream.Content.Headers.ContentLength is { } length)
        http.Response.ContentLength = length;
    if (upstream.Content.Headers.ContentDisposition is { } disposition)
        http.Response.Headers.ContentDisposition = disposition.ToString();
    if (upstream.Headers.AcceptRanges.Count > 0)
        http.Response.Headers.AcceptRanges = string.Join(", ", upstream.Headers.AcceptRanges);
    if (upstream.Content.Headers.ContentRange is { } contentRange)
        http.Response.Headers.ContentRange = contentRange.ToString();

    await using var stream = await upstream.Content.ReadAsStreamAsync(cancellationToken);
    await stream.CopyToAsync(http.Response.Body, cancellationToken);
}).RequireAuthorization();

// ── Clio Manage OAuth endpoints (connect / callback / disconnect) ───────────
app.MapGet("/media/versions/{versionId:guid}/content", async (Guid versionId, HttpContext http, ApiClient api, CancellationToken token) =>
{
    using var upstream = await api.GetMediaContentResponseAsync(versionId, http.Request.Headers.Range.ToString(), token);
    http.Response.StatusCode = (int)upstream.StatusCode;
    http.Response.Headers.CacheControl = "no-store";
    if (!upstream.IsSuccessStatusCode) return;
    http.Response.ContentType = upstream.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
    if (upstream.Content.Headers.ContentLength is { } length) http.Response.ContentLength = length;
    if (upstream.Content.Headers.ContentRange is { } range) http.Response.Headers.ContentRange = range.ToString();
    if (upstream.Headers.AcceptRanges.Count > 0) http.Response.Headers.AcceptRanges = string.Join(", ", upstream.Headers.AcceptRanges);
    await using var stream = await upstream.Content.ReadAsStreamAsync(token);
    await stream.CopyToAsync(http.Response.Body, token);
}).RequireAuthorization();

app.MapClioOAuth();

app.MapRazorComponents<Legal.Web.App>()
    .AddInteractiveServerRenderMode();
app.Run();
