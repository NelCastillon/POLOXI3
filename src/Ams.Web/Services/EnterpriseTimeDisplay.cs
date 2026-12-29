using System.Globalization;
using System.Net.Http.Json;
using Ams.Application.Common.Time;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    public event Func<Task>? TimeContextChanged;
    private async Task NotifyTimeContextChangedAsync()
    {
        if (TimeContextChanged is not { } handlers) return;
        foreach (Func<Task> handler in handlers.GetInvocationList()) await handler();
    }
    public Task<TimeContextDto?> GetTimeContextAsync(CancellationToken cancellationToken = default)
        => _httpClient.GetFromJsonAsync<TimeContextDto>("api/time-context", cancellationToken);
    public async Task<IReadOnlyList<string>> GetTimeZoneOptionsAsync(CancellationToken cancellationToken = default)
        => await _httpClient.GetFromJsonAsync<string[]>("api/time-context/options", cancellationToken) ?? [];
}

public sealed class EnterpriseTimeDisplay : IDisposable
{
    private readonly ApiClient api;
    private readonly CurrentUserContext currentUser;
    private long _revision;
    private long _loadedRevision = -1;
    private TimeZoneInfo? _businessZone;
    public EnterpriseTimeDisplay(ApiClient api, CurrentUserContext currentUser)
    {
        this.api = api;
        this.currentUser = currentUser;
        api.TimeContextChanged += RefreshAsync;
    }
    public void Invalidate() => Interlocked.Increment(ref _revision);
    public async Task RefreshAsync() { Invalidate(); await InitializeAsync(); Changed?.Invoke(); }
    public event Action? Changed;
    public void Dispose() => api.TimeContextChanged -= RefreshAsync;
    private TimeZoneInfo? _zone;
    private (Guid Tenant, Guid User)? _identity;
    private readonly SemaphoreSlim _gate = new(1);
    public string? Error { get; private set; }
    public string ZoneId => _zone?.Id ?? "UTC";
    public async Task InitializeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var user = await currentUser.GetAsync();
            if (user is null) { _zone = null; _businessZone = null; _identity = null; Error = null; return; }
            var identity = (user.TenantId, user.UserId);
            var revision = Interlocked.Read(ref _revision);
            if (_identity == identity && _zone is not null && _loadedRevision == revision) return;
            _zone = null; _businessZone = null; _identity = null; Error = null;
            var context = await api.GetTimeContextAsync() ?? throw new InvalidOperationException("Timezone context is unavailable.");
            var zone = EnterpriseTime.ResolveZone(context.UserTimeZoneId, context.TenantTimeZoneId);
            var businessZone = EnterpriseTime.ResolveZone(null, context.TenantTimeZoneId);
            var latest = await currentUser.GetAsync();
            if (latest is null || (latest.TenantId, latest.UserId) != identity || Interlocked.Read(ref _revision) != revision) return;
            _zone = zone;
            _businessZone = businessZone;
            _identity = identity;
            _loadedRevision = revision;
        }
        catch (Exception ex) { Error = $"Timezone settings could not be loaded: {ex.Message}. Timestamps are labeled UTC."; }
        finally { _gate.Release(); }
    }
    public string Format(DateTime utc, string format = "MMM d, yyyy h:mm tt")
    {
        var value = EnterpriseTime.ForDisplay(utc, Zone);
        return value.ToString(format, CultureInfo.CurrentCulture) + " " + value.ToString("zzz", CultureInfo.InvariantCulture) + " " + ZoneId;
    }
    public string Format(DateTime? utc, string format = "MMM d, yyyy h:mm tt")
        => utc.HasValue ? Format(utc.Value, format) : "Not recorded";
    public TimeZoneInfo Zone => _zone ?? TimeZoneInfo.Utc;
    public DateTime LocalValue(DateTime utc) => EnterpriseTime.ForDisplay(utc, Zone).DateTime;
    public DateTime? LocalValue(DateTime? utc) => utc.HasValue ? LocalValue(utc.Value) : null;
    public DateTime InputToUtc(DateTime local) => EnterpriseTime.LocalToUtc(local, RequireZone());
    public (DateTime StartUtc, DateTime EndUtc) DayBounds(DateTime date) => EnterpriseTime.DayBounds(DateOnly.FromDateTime(date), RequireZone());
    public DateTime BusinessToday => EnterpriseTime.ForDisplay(DateTime.UtcNow, _businessZone ?? throw new InvalidOperationException("Business timezone settings must be loaded before calculating a business date.")).Date;
    private TimeZoneInfo RequireZone() => _zone ?? throw new InvalidOperationException("Timezone settings must be loaded before entering a local timestamp.");
}
