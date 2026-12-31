using Ams.Web;
using Ams.Web.Components;
using Ams.Web.Security;
using Ams.Web.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Infrastructure.DependencyInjection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Threading.RateLimiting;
using System.Security.Claims;

var builder = WebApplication.CreateBuilder(args);
var golden = await GoldenRuntime.ConfigureAsync(builder, api: false);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddControllers(options =>
{
    options.Filters.Add(new IgnoreAntiforgeryTokenAttribute());
});

builder.Services.Configure<ContactIntakeSecurityOptions>(builder.Configuration.GetSection("ContactIntake:Security"));

var contactAllowedOrigins = builder.Configuration.GetSection("ContactIntake:AllowedOrigins").Get<string[]>() ?? [];
var contactSecurityOptions = builder.Configuration.GetSection("ContactIntake:Security").Get<ContactIntakeSecurityOptions>() ?? new();
builder.Services.AddCors(options =>
{
    options.AddPolicy("ContactIntake", policy =>
    {
        if (contactAllowedOrigins.Length > 0)
        {
            policy.WithOrigins(contactAllowedOrigins)
                .SetIsOriginAllowedToAllowWildcardSubdomains()
                .WithMethods("GET", "POST", "OPTIONS")
                .WithHeaders(
                    "accept",
                    "content-type",
                    "x-requested-with",
                    "x-contact-rendered-at",
                    "x-contact-elapsed-ms",
                    "x-contact-honeypot")
                .SetPreflightMaxAge(TimeSpan.FromHours(1));
        }
    });
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("ContactIntake", httpContext =>
    {
        var forwardedFor = httpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        var ipAddress = forwardedFor?.Split(',').FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(ipAddress))
            ipAddress = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        var userAgent = httpContext.Request.Headers.UserAgent.ToString();
        var partitionKey = $"{ipAddress}|{userAgent.GetHashCode(StringComparison.Ordinal)}";

        return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, contactSecurityOptions.PermitLimit),
            Window = TimeSpan.FromMinutes(Math.Max(1, contactSecurityOptions.WindowMinutes)),
            QueueLimit = Math.Max(0, contactSecurityOptions.QueueLimit),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            AutoReplenishment = true
        });
    });
});

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = golden ? "__Host-Ams.GoldenWork" : "__Host-Ams.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.LoginPath = "/login";
        options.LogoutPath = "/auth/sign-out";
        options.AccessDeniedPath = "/login";
        options.SlidingExpiration = false;
        options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
    });
builder.Services.AddAuthorization(options =>
{
    foreach (var name in UsersAccessPolicies.All)
        options.AddPolicy(name, policy => policy.RequireAssertion(context => UsersAccessPolicies.Allows(context.User, name)));
    options.AddPolicy("TenantAdmin", policy => policy.RequireRole("SYSTEM_ADMIN", "TENANT_ADMIN"));
    options.AddPolicy("FinancialIntegrity", policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
        context.User.IsInRole("TENANT_ADMIN") || (context.User.IsInRole("ACCOUNTING") && context.User.HasClaim("permission", "FINANCE_VIEW")
            && context.User.HasClaim("permission", "BILLING_VIEW") && context.User.HasClaim("permission", "COMMISSION_VIEW"))));
    options.AddPolicy("CarrierIntegrity", policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
        context.User.IsInRole("TENANT_ADMIN") || context.User.HasClaim("permission", "CARRIER_CONFIG_MANAGE")));
    foreach (var name in new[] { Ams.Application.Common.AgencyDashboardAccess.Admin, Ams.Application.Common.AgencyDashboardAccess.Renewals, Ams.Application.Common.AgencyDashboardAccess.Claims, Ams.Application.Common.AgencyDashboardAccess.Billing })
        options.AddPolicy(name, policy => policy.RequireAssertion(context => Ams.Application.Common.AgencyDashboardAccess.Allows(context.User, name)));
    options.AddPolicy("UsersManage", policy => policy.AddRequirements(new PermissionRequirement("USER_MANAGE")));
    options.AddPolicy("RolesManage", policy => policy.AddRequirements(new PermissionRequirement("ROLE_MANAGE")));
    options.AddPolicy("ReportsView", policy => policy.AddRequirements(new PermissionRequirement("REPORT_VIEW")));
    options.AddPolicy("CrmView", policy => policy.AddRequirements(new PermissionRequirement("CRM_VIEW")));
    options.AddPolicy("BillingView", policy => policy.AddRequirements(new PermissionRequirement("BILLING_VIEW")));
    foreach (var permission in new[]
    {
        KnowledgePolicies.ConceptsRead,
        KnowledgePolicies.ConceptsManage,
        KnowledgePolicies.MappingsRead,
        KnowledgePolicies.MappingsManage,
        KnowledgePolicies.MappingsApprove,
        KnowledgePolicies.RulesManage,
        KnowledgePolicies.Publish,
        KnowledgePolicies.Import,
        KnowledgePolicies.AuditRead,
        DocumentIntakePolicies.Read,
        DocumentIntakePolicies.Upload,
        DocumentIntakePolicies.Review,
        DocumentIntakePolicies.Reprocess,
        DocumentIntakePolicies.Promote,
        DocumentIntakePolicies.Admin
    }.Concat(IntelligencePolicies.All))
    {
        options.AddPolicy(permission, policy => policy.AddRequirements(new PermissionRequirement(permission)));
    }
});
builder.Services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddScoped<IContactIntakeNotificationService, ContactIntakeNotificationService>();

// Scoped: each Blazor Server circuit gets its own shell state
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ShellStateService>();
builder.Services.AddScoped<BreadcrumbService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<NavigationContextService>();
builder.Services.AddScoped<ConfirmationDialogService>();
builder.Services.AddScoped<LeadDialogService>();
builder.Services.AddScoped<CurrentUserContext>();
builder.Services.AddScoped<EnterpriseTimeDisplay>();
builder.Services.AddTransient<LeadScoringRealtimeClient>();

builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient("AmsApi", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Api:BaseUrl"] ?? "https://localhost:7051/");
    // Long-running intelligence searches (POLOXI Wide progressive disambiguation) can exceed the
    // 100-second HttpClient default; the pipeline governs its own budgets via AI.FeaturePolicy.
    client.Timeout = TimeSpan.FromSeconds(300);
});
builder.Services.AddKeyedScoped<HttpClient>("AmsApi", (services, _) =>
{
    var handler = new ApiCredentialHandler(services.GetRequiredService<Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider>(), services.GetRequiredService<IHttpContextAccessor>())
    {
        InnerHandler = services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler("AmsApi")
    };
    return new HttpClient(handler)
    {
        BaseAddress = new Uri(builder.Configuration["Api:BaseUrl"] ?? "https://localhost:7051/"),
        Timeout = TimeSpan.FromSeconds(300)
    };
});
builder.Services.AddScoped<ApiClient>(services => new ApiClient(services.GetRequiredKeyedService<HttpClient>("AmsApi")));
builder.Services.AddScoped<ProducerWorkbenchApiClient>(services => new ProducerWorkbenchApiClient(services.GetRequiredKeyedService<HttpClient>("AmsApi")));

var app = builder.Build();
if (golden)
{
    app.Use(async (context, next) =>
    {
        var path = context.Request.Path;
        if (path == "/login" || path == "/auth/sign-in" || path == "/finance/journalentries" ||
            path.StartsWithSegments("/_blazor") || path.StartsWithSegments("/_framework") ||
            (HttpMethods.IsGet(context.Request.Method) && Path.HasExtension(path.Value)))
            await next();
        else context.Response.StatusCode = StatusCodes.Status403Forbidden;
    });
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.MapStaticAssets();

app.MapPost("/auth/sign-in", async (
    [FromForm] LoginForm form,
    ApiClient apiClient,
    HttpContext httpContext,
    CancellationToken cancellationToken) =>
{
    static string loginRedirect(string message, LoginForm form) =>
        $"/login?error={Uri.EscapeDataString(message)}&email={Uri.EscapeDataString(form.Email ?? string.Empty)}&tenant={Uri.EscapeDataString(form.Tenant ?? string.Empty)}&returnUrl={Uri.EscapeDataString(form.ReturnUrl ?? string.Empty)}";

    var email = (form.Email ?? string.Empty).Trim();
    var tenantText = (form.Tenant ?? string.Empty).Trim();
    var password = form.Password ?? string.Empty;

    if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(tenantText) || string.IsNullOrWhiteSpace(password))
    {
        return Results.Redirect(loginRedirect("Enter your organization, email, and password.", form));
    }

    TenantDto? tenant;
    try
    {
        tenant = await apiClient.ResolveLoginOrganizationAsync(tenantText, cancellationToken);
    }
    catch (HttpRequestException ex)
    {
        return Results.Redirect(loginRedirect($"The AMS API could not be reached or returned an error: {ex.Message}", form));
    }

    if (tenant is null || !tenant.IsActive || !string.Equals(tenant.StatusCode, "Active", StringComparison.OrdinalIgnoreCase))
    {
        return Results.Redirect(loginRedirect("The organization is not active or could not be found.", form));
    }

    LoginValidationResultDto? loginResult;
    try
    {
        loginResult = await apiClient.ValidateLoginAsync(tenant.TenantId, email, password, cancellationToken);
    }
    catch (HttpRequestException ex)
    {
        return Results.Redirect(loginRedirect($"The AMS API could not validate the credentials: {ex.Message}", form));
    }

    if (loginResult is null)
    {
        return Results.Redirect(loginRedirect("The credentials provided could not be verified.", form));
    }

    if (loginResult.RequiresTwoFactor)
    {
        if (loginResult.Challenge is null)
        {
            return Results.Redirect(loginRedirect("Two-factor authentication could not be started for this account.", form));
        }

        var twoFactorUrl = $"/login/2fa?tenantId={loginResult.Challenge.TenantId}&challengeId={loginResult.Challenge.ChallengeId}&destination={Uri.EscapeDataString(loginResult.Challenge.DestinationMasked)}&returnUrl={Uri.EscapeDataString(form.ReturnUrl ?? string.Empty)}&rememberMe={form.RememberMe}";
        return Results.Redirect(twoFactorUrl);
    }

    if (loginResult.User is null || loginResult.User.TenantId!=tenant.TenantId || string.IsNullOrWhiteSpace(loginResult.User.AccessToken))
    {
        return Results.Redirect(loginRedirect("The credentials provided could not be verified.", form));
    }

    await SignInAuthenticatedUserAsync(httpContext, loginResult.User, tenant, form.RememberMe);

    var returnUrl = string.IsNullOrWhiteSpace(form.ReturnUrl) ? "/" : form.ReturnUrl;
    if (!returnUrl.StartsWith("/", StringComparison.Ordinal) || returnUrl.StartsWith("//", StringComparison.Ordinal))
    {
        returnUrl = "/";
    }

    return Results.Redirect(returnUrl);
});

app.MapPost("/auth/2fa/verify", async (
    [FromForm] TwoFactorLoginForm form,
    ApiClient apiClient,
    HttpContext httpContext,
    CancellationToken cancellationToken) =>
{
    static string verifyRedirect(string message, TwoFactorLoginForm form) =>
        $"/login/2fa?tenantId={form.TenantId}&challengeId={form.ChallengeId}&destination={Uri.EscapeDataString(form.Destination ?? string.Empty)}&returnUrl={Uri.EscapeDataString(form.ReturnUrl ?? string.Empty)}&rememberMe={form.RememberMe}&error={Uri.EscapeDataString(message)}";

    if (form.TenantId == Guid.Empty || form.ChallengeId == Guid.Empty || string.IsNullOrWhiteSpace(form.Code))
    {
        return Results.Redirect(verifyRedirect("Enter the SMS verification code.", form));
    }

    AuthenticatedUserDto? user;
    try
    {
        user = await apiClient.VerifyTwoFactorAsync(new VerifyTwoFactorRequest
        {
            TenantId = form.TenantId,
            ChallengeId = form.ChallengeId,
            Code = form.Code.Trim()
        }, cancellationToken);
    }
    catch (HttpRequestException ex)
    {
        return Results.Redirect(verifyRedirect($"The AMS API could not verify the SMS code: {ex.Message}", form));
    }

    if (user is null)
    {
        return Results.Redirect(verifyRedirect("The SMS verification code could not be verified.", form));
    }

    if (user.TenantId!=form.TenantId || string.IsNullOrWhiteSpace(user.AccessToken))
    {
        return Results.Redirect(verifyRedirect("The organization context could not be loaded.", form));
    }
    var tenant=new TenantDto { TenantId=user.TenantId,TenantCode=user.TenantCode,TenantName=user.TenantName,IsActive=true,StatusCode="Active" };

    await SignInAuthenticatedUserAsync(httpContext, user, tenant, form.RememberMe);

    var returnUrl = string.IsNullOrWhiteSpace(form.ReturnUrl) ? "/" : form.ReturnUrl;
    if (!returnUrl.StartsWith("/", StringComparison.Ordinal) || returnUrl.StartsWith("//", StringComparison.Ordinal))
    {
        returnUrl = "/";
    }

    return Results.Redirect(returnUrl);
});

static async Task SignInAuthenticatedUserAsync(HttpContext httpContext, AuthenticatedUserDto user, TenantDto tenant, bool rememberMe)
{
    if(user.TenantId!=tenant.TenantId || string.IsNullOrWhiteSpace(user.AccessToken) || user.AccessTokenExpiresUtc is null || user.AccessTokenExpiresUtc<=DateTimeOffset.UtcNow)
        throw new InvalidOperationException("Authenticated organization or API credential is invalid.");
    var claims = new List<Claim>
    {
        new(ClaimTypes.NameIdentifier, user.UserId.ToString()),
        new(ClaimTypes.Name, string.IsNullOrWhiteSpace(user.DisplayName) ? user.FullName : user.DisplayName),
        new(ClaimTypes.Email, user.Email),
        new("sub", user.UserId.ToString()),
        new("tenant_id", user.TenantId.ToString()),
        new("tenantId", user.TenantId.ToString()),
        new("tenant_code", tenant.TenantCode),
        new("tenant_name", tenant.TenantName),
        new("user_name", user.UserName),
        new("mfa_enabled", user.MfaEnabled.ToString()),
        new("ams_api_access_token",user.AccessToken)
    };

    foreach (var role in user.RoleCodes)
    {
        claims.Add(new Claim(ClaimTypes.Role, role));
    }

    foreach (var permission in user.PermissionCodes)
    {
        claims.Add(new Claim("permission", permission));
    }

    var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
    var principal = new ClaimsPrincipal(identity);
    var properties = new AuthenticationProperties
    {
        IsPersistent = rememberMe,
        ExpiresUtc = user.AccessTokenExpiresUtc,
        AllowRefresh = false
    };

    await httpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, properties);
}

app.MapGet("/auth/sign-out", async (HttpContext httpContext) =>
{
    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login?signedOut=true");
});

app.MapControllers();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

public sealed class LoginForm
{
    public string? Tenant { get; set; }
    public string? Email { get; set; }
    public string? Password { get; set; }
    public bool RememberMe { get; set; }
    public string? ReturnUrl { get; set; }
}

public sealed class TwoFactorLoginForm
{
    public Guid TenantId { get; set; }
    public Guid ChallengeId { get; set; }
    public string? Code { get; set; }
    public string? Destination { get; set; }
    public bool RememberMe { get; set; }
    public string? ReturnUrl { get; set; }
}
