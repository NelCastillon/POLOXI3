using Ams.Application.Common.Dtos;

namespace Ams.Application.Abstractions.Services;

public interface ITenantDomainHosting
{
    Task VerifyOwnershipAsync(TenantDomainDto domain, CancellationToken cancellationToken = default);
    Task<TenantDomainHostingState> GetStateAsync(TenantDomainDto domain, CancellationToken cancellationToken = default);
    Task<TenantDomainHostingState> BindAsync(TenantDomainDto domain, CancellationToken cancellationToken = default);
}

public sealed record TenantDomainHostingState(bool Configured, string Provider, string Status, string? DnsTarget, string? ValidationHost, string? ValidationToken, string? CertificateStatus, string Message);
