using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Tenants;
using Ams.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Ams.Application.Tests;

public sealed class TenantDomainEnterpriseTests
{
    [Theory]
    [InlineData(" Portal.Example.com. ", "portal.example.com")]
    [InlineData("bücher.example", "xn--bcher-kva.example")]
    public void HostnamesNormalize(string input, string expected)
        => Assert.Equal(expected, TenantDomainValidation.NormalizeHost(input));

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("*.example.com")]
    [InlineData("127.0.0.1")]
    [InlineData("example.com:443")]
    [InlineData("bad_name.example")]
    [InlineData("host.local")]
    public void InvalidHostnamesAreRejected(string input)
        => Assert.Throws<ValidationException>(() => TenantDomainValidation.NormalizeHost(input));

    [Theory]
    [InlineData("http://portal.example.com")]
    [InlineData("https://user:pass@portal.example.com")]
    [InlineData("https://portal.example.com:444")]
    [InlineData("https://127.0.0.1")]
    public void UnsafeRedirectsAreRejected(string input)
        => Assert.Throws<ValidationException>(() => TenantDomainValidation.NormalizeRedirect(input));

    [Fact]
    public void RedirectCannotLoopToSource()
        => Assert.Throws<ValidationException>(() => TenantDomainValidation.NormalizeRedirect("https://portal.example.com/path", "portal.example.com"));

    [Theory]
    [InlineData("_ams-verification.portal.example.com.", "ams-verify=proof", 16, true)]
    [InlineData("unrelated.example.com.", "ams-verify=proof", 16, false)]
    [InlineData("_ams-verification.portal.example.com.", "wrong", 16, false)]
    [InlineData("_ams-verification.portal.example.com.", "ams-verify=proof", 5, false)]
    public async Task DnsVerificationRequiresCorrectOwnerTypeAndToken(string owner, string token, int type, bool valid)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { Status = 0, Answer = new[] { new { name = owner, type, data = $"\"{token}\"" } } });
        using var handler = new DnsHandler(json);
        using var http = new HttpClient(handler);
        var provider = new AzureTenantDomainHosting(http, new ConfigurationBuilder().Build());
        var domain = new TenantDomainDto { DomainName = "portal.example.com", VerificationToken = "ams-verify=proof" };
        if (valid) await provider.VerifyOwnershipAsync(domain);
        else await Assert.ThrowsAsync<ValidationException>(() => provider.VerifyOwnershipAsync(domain));
        Assert.Contains("_ams-verification.portal.example.com", handler.RequestUri!.Query);
    }

    [Fact]
    public async Task UnconfiguredHostingNeverCallsAzureOrClaimsHttps()
    {
        using var handler = new DnsHandler("{}");
        using var http = new HttpClient(handler);
        var provider = new AzureTenantDomainHosting(http, new ConfigurationBuilder().Build());
        var domain = new TenantDomainDto { DomainName = "portal.example.com" };
        var state = await provider.GetStateAsync(domain);
        Assert.False(state.Configured);
        Assert.Null(state.CertificateStatus);
        await Assert.ThrowsAsync<ValidationException>(() => provider.BindAsync(domain));
        Assert.Null(handler.RequestUri);
    }

    [Fact]
    public void RegistryAndUiPreserveEnterpriseBoundaries()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string Read(string path) => File.ReadAllText(Path.Combine(root, path));
        var sql = Read("src/Ams.Infrastructure/Persistence/Repositories/TenantDomainRepository.cs");
        Assert.Contains("System.Data.IsolationLevel.Serializable", sql);
        Assert.Contains("This hostname is already registered.", sql);
        Assert.Contains("WHERE TenantId=@TenantId AND TenantDomainId = @DomainId", sql);
        Assert.Contains("AND IsPrimary=0", sql);
        Assert.DoesNotContain("SslStatusCode          = 'Provisioning'", sql);
        var page = Read("src/Ams.Web/Components/Pages/Platform/Tenants/TenantDomains.razor");
        Assert.DoesNotContain("<AppGrid", page);
        Assert.DoesNotContain("<AppModal", page);
        Assert.Contains("um-field--full dm-modal-content", page);
        Assert.Contains("@onclick:stopPropagation=\"true\"", page);
        Assert.Contains("Check public DNS", page);
        Assert.Contains("Confirm primary change", page);
        Assert.Contains("dm-kpi--active", page);
        var css = Read("src/Ams.Web/Components/Pages/Platform/Tenants/TenantDomains.razor.css");
        Assert.DoesNotContain("!important", css);
        Assert.DoesNotContain(":root", css);
        Assert.Contains(".dm-detail-grid", css);
    }

    private sealed class DnsHandler(string json) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
