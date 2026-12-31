using Ams.Application.Features.Carriers;
using System.Net.Http.Json;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    private const string PortalRoute = "api/carriers/portal";
    public async Task<MarketDestination[]> MarketLinksAsync(Guid submission, Guid market, Guid carrier) =>
        await _httpClient.GetFromJsonAsync<MarketDestination[]>($"{PortalRoute}/submissions/{submission}/markets/{market}/{carrier}") ?? [];
    public async Task<CarrierPortalReport> CarrierPortalAsync() => await _httpClient.GetFromJsonAsync<CarrierPortalReport>(PortalRoute)
        ?? throw new InvalidOperationException("Carrier workspace unavailable.");
    public async Task<CarrierEvent[]> CarrierEventsAsync(Guid carrier) => await _httpClient.GetFromJsonAsync<CarrierEvent[]>($"{PortalRoute}/{carrier}/events") ?? [];

    public async Task<string> ResolveCarrierLinkAsync(Guid link)
    {
        using var response = await _httpClient.GetAsync($"{PortalRoute}/links/{link}/launch");
        await EnsurePortalAsync(response);
        var result = await response.Content.ReadFromJsonAsync<LaunchTarget>();
        if (!Uri.TryCreate(result?.Url,UriKind.Absolute,out var uri) || uri.Scheme!=Uri.UriSchemeHttps) throw new InvalidOperationException("Invalid destination.");
        return uri.AbsoluteUri;
    }
    private sealed record LaunchTarget(string Url);

    public async Task RequestCarrierLinkAsync(Guid carrier,CarrierLinkRequest request)
    {
        using var response = await _httpClient.PostAsJsonAsync($"{PortalRoute}/{carrier}/links",request);
        await EnsurePortalAsync(response);
    }

    public async Task ChangeCarrierLinkAsync(Guid link,bool retire)
    {
        var path = $"{PortalRoute}/links/{link}";
        using var response = retire ? await _httpClient.DeleteAsync(path) : await _httpClient.PostAsync(path+"/verify",null);
        await EnsurePortalAsync(response);
    }

    private static async Task EnsurePortalAsync(HttpResponseMessage response)
    {
        if (response.StatusCode is System.Net.HttpStatusCode.Conflict or System.Net.HttpStatusCode.BadRequest)
            throw new InvalidOperationException(await response.Content.ReadAsStringAsync());
        response.EnsureSuccessStatusCode();
    }
}