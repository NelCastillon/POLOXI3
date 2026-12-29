using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Ams.Application.Common.Time;
using Ams.Application.Features.Iam;
using Ams.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Xunit;

namespace Ams.Application.Tests;

public sealed class EnterpriseTimeDisplayTests
{
    [Fact]
    public async Task FailedSave_DoesNotRefreshAndIdentityChangeDuringReadDoesNotPublish()
    {
        var auth = new TestAuthentication();
        var handler = new ContextHandler();
        using var api = new ApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://test/") });
        using var display = new EnterpriseTimeDisplay(api, new CurrentUserContext(auth, new TestNavigation()));
        await display.InitializeAsync();
        handler.WriteStatus = HttpStatusCode.BadRequest;
        await Assert.ThrowsAsync<HttpRequestException>(() => api.UpdateUserAsync(auth.UserId, new UpdateUserRequest()));
        Assert.Equal(1, handler.Reads);
        Assert.Equal("America/New_York", display.ZoneId);
        var at = new DateTime(2026, 1, 1, 12, 30, 0, DateTimeKind.Utc);
        Assert.StartsWith(display.LocalValue(at).ToString("d"), display.Format(at, "d"));
        handler.BeforeRead = () => { auth.UserId = Guid.NewGuid(); return Task.CompletedTask; };
        await display.RefreshAsync();
        Assert.Equal("UTC", display.ZoneId);
        Assert.Throws<InvalidOperationException>(() => display.InputToUtc(DateTime.Today));
        handler.BeforeRead = null;
        handler.Context = new(null, "UTC");
        await display.InitializeAsync();
        Assert.Equal(DateTimeKind.Utc, display.InputToUtc(new DateTime(2026, 1, 1)).Kind);
    }
    [Fact]
    public async Task PreferenceSave_RefreshesSameIdentityAndRejectsDstInput()
    {
        var auth = new TestAuthentication();
        var handler = new ContextHandler();
        using var api = new ApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://test/") });
        using var display = new EnterpriseTimeDisplay(api, new CurrentUserContext(auth, new TestNavigation()));
        await display.InitializeAsync();
        Assert.Equal("America/New_York", display.ZoneId);
        Assert.Throws<ArgumentException>(() => display.InputToUtc(new(2026, 3, 8, 2, 30, 0)));
        Assert.Throws<ArgumentException>(() => display.InputToUtc(new(2026, 11, 1, 1, 30, 0)));
        Assert.Equal(23, (display.DayBounds(new(2026, 3, 8)).EndUtc - display.DayBounds(new(2026, 3, 8)).StartUtc).TotalHours);
        handler.Context = new("UTC", "UTC");
        await api.UpdateUserAsync(auth.UserId, new UpdateUserRequest { TimeZoneCode = "UTC" });
        Assert.Equal("UTC", display.ZoneId);
        await display.InitializeAsync();
        Assert.Equal("UTC", display.ZoneId);
        Assert.Equal(2, handler.Reads);
        Assert.Equal("Not recorded", display.Format((DateTime?)null));
    }

    [Fact]
    public async Task IdentityChangeAndFailedSettings_DoNotReusePreviousZone()
    {
        var auth = new TestAuthentication();
        var handler = new ContextHandler();
        using var api = new ApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://test/") });
        using var display = new EnterpriseTimeDisplay(api, new CurrentUserContext(auth, new TestNavigation()));
        await display.InitializeAsync();
        auth.UserId = Guid.NewGuid();
        handler.Context = new(null, "invalid-zone");
        await display.InitializeAsync();
        Assert.Equal("UTC", display.ZoneId);
        Assert.NotNull(display.Error);
        Assert.Throws<InvalidOperationException>(() => display.InputToUtc(DateTime.Today));
        auth.Authenticated = false;
        await display.InitializeAsync();
        Assert.Null(display.Error);
        Assert.Equal("UTC", display.ZoneId);
    }

    private sealed class ContextHandler : HttpMessageHandler
    {
        public HttpStatusCode WriteStatus { get; set; } = HttpStatusCode.NoContent;
        public Func<Task>? BeforeRead { get; set; }
        public TimeContextDto Context { get; set; } = new("America/New_York", "UTC");
        public int Reads { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                Reads++;
                if (BeforeRead is not null) await BeforeRead();
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Context) };
            }
            return new HttpResponseMessage(WriteStatus);
        }
    }
    private sealed class TestAuthentication : AuthenticationStateProvider
    {
        public Guid UserId { get; set; } = Guid.NewGuid();
        public bool Authenticated { get; set; } = true;
        private readonly Guid _tenant = Guid.NewGuid();
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", _tenant.ToString()), new Claim(ClaimTypes.NameIdentifier, UserId.ToString())], Authenticated ? "Test" : null))));
    }
    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://test/", "https://test/");
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }
}
