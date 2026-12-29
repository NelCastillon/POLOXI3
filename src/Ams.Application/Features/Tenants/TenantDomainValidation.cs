using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;

namespace Ams.Application.Features.Tenants;

public static class TenantDomainValidation
{
    public static string NormalizeHost(string value)
    {
        var host = value.Trim().TrimEnd('.');
        try { host = new IdnMapping().GetAscii(host).ToLowerInvariant(); }
        catch (ArgumentException) { throw new ValidationException("Enter a valid DNS hostname."); }
        if (host.Length > 253 || !host.Contains('.') || IPAddress.TryParse(host, out _) ||
            Uri.CheckHostName(host) != UriHostNameType.Dns || host.Split('.').Any(x => x.Length is < 1 or > 63 || x.StartsWith('-') || x.EndsWith('-') || x.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
            throw new ValidationException("Enter a public hostname only, without a scheme, port, path or wildcard.");
        if (host.EndsWith(".localhost") || host.EndsWith(".local") || host.EndsWith(".internal"))
            throw new ValidationException("Private hostnames cannot be registered as custom domains.");
        return host;
    }

    public static string? NormalizeRedirect(string? value, string? sourceHost = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Length > 500 || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort)
            throw new ValidationException("Redirect target must be an HTTPS URL without credentials or a custom port, up to 500 characters.");
        var host = NormalizeHost(uri.Host);
        if (string.Equals(host, sourceHost, StringComparison.OrdinalIgnoreCase))
            throw new ValidationException("A domain cannot redirect to itself.");
        return uri.AbsoluteUri;
    }
}

public sealed class TenantDomainHostAttribute : ValidationAttribute
{
    public override bool IsValid(object? value)
    {
        if (value is not string text || string.IsNullOrWhiteSpace(text)) return true;
        try { TenantDomainValidation.NormalizeHost(text); return true; }
        catch (ValidationException ex) { ErrorMessage = ex.Message; return false; }
    }
}

public sealed class TenantDomainRedirectAttribute : ValidationAttribute
{
    public override bool IsValid(object? value)
    {
        try { TenantDomainValidation.NormalizeRedirect(value as string); return true; }
        catch (ValidationException ex) { ErrorMessage = ex.Message; return false; }
    }
}
