using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Configuration;

namespace Ams.Infrastructure.Services;

public sealed class AzureTenantDomainHosting(HttpClient http, IConfiguration configuration) : ITenantDomainHosting
{
    private readonly TokenCredential _credential = new DefaultAzureCredential();
    private string? ResourceId => configuration["TenantDomains:Hosting:ResourceId"];
    private string Provider => configuration["TenantDomains:Hosting:Provider"] ?? "Unconfigured";
    private bool Configured => Provider == "AzureFrontDoor" && ResourceId?.StartsWith("/subscriptions/", StringComparison.Ordinal) == true && ResourceId.Contains("/providers/Microsoft.Cdn/profiles/", StringComparison.OrdinalIgnoreCase);
    private static string DomainKey(string host) => "tenant-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(host)))[..32].ToLowerInvariant();
    private string Path(TenantDomainDto domain) => $"{ResourceId}/customDomains/{DomainKey(domain.DomainName)}?api-version=2024-09-01";

    public async Task VerifyOwnershipAsync(TenantDomainDto domain, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(domain.VerificationToken)) throw new ValidationException("Domain has no ownership token; register it again before verification.");
        var name = "_ams-verification." + Ams.Application.Features.Tenants.TenantDomainValidation.NormalizeHost(domain.DomainName);
        var resolver = configuration["TenantDomains:Dns:ResolverUrl"] ?? "https://dns.google/resolve";
        if (!Uri.TryCreate(resolver, UriKind.Absolute, out var resolverUri) || resolverUri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(resolverUri.UserInfo) || !string.IsNullOrEmpty(resolverUri.Query) || !string.IsNullOrEmpty(resolverUri.Fragment))
            throw new ValidationException("DNS resolver must be an HTTPS DNS-over-HTTPS JSON endpoint without credentials, query or fragment.");
        using var response = await http.GetAsync(resolverUri.AbsoluteUri + "?type=TXT&name=" + Uri.EscapeDataString(name), cancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: cancellationToken);
        if (body?["Status"]?.GetValue<int>() != 0 || body["Answer"] is not JsonArray answers || !answers.Any(x => x?["type"]?.GetValue<int>() == 16 &&
            string.Equals(x?["name"]?.GetValue<string>()?.TrimEnd('.'), name, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x?["data"]?.GetValue<string>()?.Trim('"').Replace("\" \"", ""), domain.VerificationToken, StringComparison.Ordinal)))
            throw new ValidationException($"Ownership TXT record not found. Publish {domain.VerificationToken} at {name} and retry after DNS propagation.");
    }

    public async Task<TenantDomainHostingState> GetStateAsync(TenantDomainDto domain, CancellationToken cancellationToken = default)
    {
        if (!Configured) return new(false, Provider, "Not configured", null, null, null, null, "Configure an Azure Front Door Standard/Premium profile resource ID and endpoint DNS target. Registration alone does not enable routing or HTTPS.");
        using var response = await SendAsync(HttpMethod.Get, Path(domain), null, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return new(true, Provider, "Not bound", configuration["TenantDomains:Hosting:DnsTarget"], null, null, null, "Verify ownership, then register the custom hostname with Azure. Azure validation and route association remain required.");
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: cancellationToken);
        var p = body?["properties"];
        return new(true, Provider, p?["domainValidationState"]?.GetValue<string>() ?? "Unknown", configuration["TenantDomains:Hosting:DnsTarget"], "_dnsauth." + domain.DomainName, p?["validationProperties"]?["validationToken"]?.GetValue<string>(), p?["deploymentStatus"]?.GetValue<string>(), "Azure-reported domain validation/deployment state. Associate the hostname with the existing Front Door route and confirm managed HTTPS in Azure before use.");
    }

    public async Task<TenantDomainHostingState> BindAsync(TenantDomainDto domain, CancellationToken cancellationToken = default)
    {
        if (!Configured) throw new ValidationException("Azure Front Door hosting is not configured. Set TenantDomains:Hosting:Provider and ResourceId first.");
        await VerifyOwnershipAsync(domain, cancellationToken);
        var current = await GetStateAsync(domain, cancellationToken);
        if (current.Status != "Not bound") return current;
        var body = new JsonObject { ["properties"] = new JsonObject { ["hostName"] = domain.DomainName, ["tlsSettings"] = new JsonObject { ["certificateType"] = "ManagedCertificate", ["minimumTlsVersion"] = "TLS12" } } };
        using var response = await SendAsync(HttpMethod.Put, Path(domain), body, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await GetStateAsync(domain, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, JsonObject? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, "https://management.azure.com" + path);
        var token = await _credential.GetTokenAsync(new TokenRequestContext(["https://management.azure.com/.default"]), cancellationToken);
        request.Headers.Authorization = new("Bearer", token.Token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await http.SendAsync(request, cancellationToken);
    }
}
