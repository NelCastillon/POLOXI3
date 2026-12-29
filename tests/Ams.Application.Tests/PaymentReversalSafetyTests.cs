using System.Data;
using System.Reflection;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Payments;
using Ams.Infrastructure.Persistence.Repositories;
using Microsoft.AspNetCore.DataProtection;
using Xunit;

namespace Ams.Application.Tests;

public sealed class PaymentReversalSafetyTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1.001)]
    public async Task InvalidRefundAmounts_DoNotAccessDatabase(double amount)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => new PaymentPlatformRepository(new RejectFactory(), new EphemeralDataProtectionProvider()).ReserveReversalAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), (decimal)amount, false, "{}"));
    }

    [Fact]
    public async Task UncertainRefund_PreservesReservationAndDoesNotScheduleReplay()
    {
        var repository = DispatchProxy.Create<IPaymentPlatformRepository, RepositoryProxy>();
        var proxy = (RepositoryProxy)(object)repository;
        var gateway = DispatchProxy.Create<IPaymentProcessorGateway, GatewayProxy>();
        var service = new PaymentPlatformService(repository, [gateway]);
        var result = await service.RefundAsync(new RefundPaymentRequest { TenantId = proxy.Tenant, PaymentId = Guid.NewGuid(), PaymentGatewayCredentialId = proxy.Credential, Amount = 10 });
        Assert.True(proxy.Reserved);
        Assert.Same(result, proxy.Saved);
        Assert.Equal("RequiresAction", result.StatusCode);
        Assert.Null(result.NextRetryDateUtc);
        Assert.Null(result.ProviderOperationId);
        Assert.Null(result.CompletedDateUtc);
        Assert.Contains("uncertain", result.FailureMessage);
    }

    public class RepositoryProxy : DispatchProxy
    {
        public Guid Tenant { get; } = Guid.NewGuid();
        public Guid Credential { get; } = Guid.NewGuid();
        public bool Reserved { get; private set; }
        public PaymentProcessorOperationDto? Saved { get; private set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case "GetCredentialByIdAsync": return Task.FromResult<PaymentGatewayCredentialDto?>(new() { TenantId = Tenant, PaymentGatewayCredentialId = Credential, ProviderCode = "TestProvider", IsActive = true });
                case "GetCredentialSecretsAsync": return Task.FromResult<IReadOnlyDictionary<PaymentCredentialSecretKind, string>>(new Dictionary<PaymentCredentialSecretKind, string>());
                case "ReserveReversalAsync": Reserved = true; return Task.FromResult(new PaymentProcessorOperationDto { TenantId = Tenant, PaymentGatewayCredentialId = Credential, ProviderOperationId = "original", OperationType = "Refund", CurrencyCode = "EUR", Amount = 10 });
                case "UpdateOperationAsync": Saved = (PaymentProcessorOperationDto)args![0]!; return Task.CompletedTask;
                default: throw new InvalidOperationException($"Unexpected repository call {method.Name}");
            }
        }
    }

    public class GatewayProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "get_ProviderCode" => "TestProvider",
            "RefundAsync" => Task.FromException<PaymentProcessorGatewayResult>(new TimeoutException("Provider response lost")),
            _ => throw new InvalidOperationException($"Unexpected gateway call {method.Name}")
        };
    }

    private sealed class RejectFactory : ISqlConnectionFactory
    {
        public Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default) => throw new Xunit.Sdk.XunitException("Invalid reversal accessed SQL.");
    }
}
