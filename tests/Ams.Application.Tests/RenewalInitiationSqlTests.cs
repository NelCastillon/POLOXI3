using Ams.Application.Features.RenewalRetention;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

[CollectionDefinition("Renewal initiation SQL isolation", DisableParallelization = true)]
public sealed class RenewalInitiationSqlCollection { }

[Collection("Renewal initiation SQL isolation")]
public sealed class RenewalInitiationSqlTests
{
    [Theory]
    [InlineData(1, 2, 5)]
    [InlineData(3, 8, 5)]
    [InlineData(11, 1, 4)]
    public async Task Initiation_UsesTenantMidnightCalendarWindowAndIsIdempotent(int month, int day, int midnightUtcHour)
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        using var probe = await factory.CreateOpenConnectionAsync();
        var source = await probe.QueryFirstAsync<Source>("SELECT TOP(1) p.TenantId,p.PolicyId FROM Submissions.BoundPolicy p JOIN Client.Account a ON a.TenantId=p.TenantId AND a.AccountId=p.AccountId AND a.IsDeleted=0 JOIN Renewal.AutomationSetting s ON s.TenantId=p.TenantId AND s.IsDeleted=0 WHERE p.IsDeleted=0 ORDER BY p.PolicyId;");
        var clock = new FixedClock();
        clock.Now = new DateTimeOffset(2026, month, day, 0, 30, 0, TimeSpan.Zero);
        var expiration = new DateTime(2026, month, day).AddDays(2);
        var repository = new RenewalRetentionRepository(factory, clock);
        var marker = "Rollback temporal renewal regression";
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new PromotionTransaction(factory).ExecuteAsync(source.TenantId, Guid.NewGuid(), async () =>
        {
            using var cn = await factory.CreateOpenConnectionAsync();
            await cn.ExecuteAsync("UPDATE Core.Tenant SET TimeZoneId='America/New_York' WHERE TenantId=@TenantId; UPDATE Renewal.AutomationSetting SET IsEnabled=1,InitiationLeadDays=2 WHERE TenantId=@TenantId AND IsDeleted=0; UPDATE Policy.PolicyTerm SET IsDeleted=1 WHERE TenantId=@TenantId;", source);
            var termId = Guid.NewGuid();
            await cn.ExecuteAsync("INSERT Policy.PolicyTerm(PolicyTermId,TenantId,PolicyId,TermNumber,EffectiveDate,ExpirationDate,TermStatusCode,TransactionTypeCode) SELECT @termId,@TenantId,@PolicyId,COALESCE(MAX(TermNumber),0)+1,@effective,@expiration,'Active','Renewal' FROM Policy.PolicyTerm WHERE TenantId=@TenantId AND PolicyId=@PolicyId;", new { source.TenantId, source.PolicyId, termId, expiration, effective = expiration.AddYears(-1) });
            var request = new InitiateEligibleRenewalsRequest(source.TenantId, "Manual", null, 500);
            var before = await repository.InitiateEligibleAsync(request);
            Assert.Equal(0, before.CreatedCases);
            clock.Now = new DateTimeOffset(2026, month, day, midnightUtcHour, 30, 0, TimeSpan.Zero);
            var after = await repository.InitiateEligibleAsync(request);
            Assert.Equal(1, after.CreatedCases);
            Assert.Equal(0, (await repository.InitiateEligibleAsync(request)).CreatedCases);
            var due = await cn.QuerySingleAsync<DateTime>("SELECT NextActionDueDate FROM Renewal.RetentionCase WHERE TenantId=@TenantId AND SourcePolicyTermId=@termId AND IsDeleted=0;", new { source.TenantId, termId });
            Assert.Equal(new DateTime(2026, month, day).AddDays(7), due);
            return await Task.FromException<bool>(new InvalidOperationException(marker));
        }, CancellationToken.None));
        Assert.Equal(marker, error.Message);
    }

    [Fact(Skip = "Requires two authoritative tenants with bound policies and renewal automation settings; current integration database contains only one.")]
    public async Task NullTenantBatch_UsesEachTenantCalendarDateWithoutCrossTenantCases()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        using var probe = await factory.CreateOpenConnectionAsync();
        var sources = (await probe.QueryAsync<Source>("SELECT TenantId,PolicyId FROM (SELECT p.TenantId,p.PolicyId,ROW_NUMBER() OVER(PARTITION BY p.TenantId ORDER BY p.PolicyId) rn FROM Submissions.BoundPolicy p JOIN Client.Account a ON a.TenantId=p.TenantId AND a.AccountId=p.AccountId AND a.IsDeleted=0 JOIN Renewal.AutomationSetting s ON s.TenantId=p.TenantId AND s.IsDeleted=0 JOIN Core.Tenant t ON t.TenantId=p.TenantId AND t.IsDeleted=0 WHERE p.IsDeleted=0) candidates WHERE rn=1 ORDER BY TenantId;")).Take(2).ToArray();
        Assert.Equal(2, sources.Length);
        var clock = new FixedClock { Now = new DateTimeOffset(2026, 3, 8, 7, 30, 0, TimeSpan.Zero) };
        var repository = new RenewalRetentionRepository(factory, clock);
        const string marker = "Rollback multi-tenant temporal regression";
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new PromotionTransaction(factory).ExecuteAsync(sources[0].TenantId, Guid.NewGuid(), async () =>
        {
            using var cn = await factory.CreateOpenConnectionAsync();
            await cn.ExecuteAsync("UPDATE Renewal.AutomationSetting SET IsEnabled=0 WHERE IsDeleted=0;");
            var terms = new List<Guid>();
            for (var i = 0; i < sources.Length; i++)
            {
                var source = sources[i];
                var termId = Guid.NewGuid();
                terms.Add(termId);
                await cn.ExecuteAsync("UPDATE Core.Tenant SET TimeZoneId=@zone WHERE TenantId=@TenantId; UPDATE Renewal.AutomationSetting SET IsEnabled=1,InitiationLeadDays=2 WHERE TenantId=@TenantId AND IsDeleted=0; UPDATE Policy.PolicyTerm SET IsDeleted=1 WHERE TenantId=@TenantId; INSERT Policy.PolicyTerm(PolicyTermId,TenantId,PolicyId,TermNumber,EffectiveDate,ExpirationDate,TermStatusCode,TransactionTypeCode) SELECT @termId,@TenantId,@PolicyId,COALESCE(MAX(TermNumber),0)+1,'2025-03-10','2026-03-10','Active','Renewal' FROM Policy.PolicyTerm WHERE TenantId=@TenantId AND PolicyId=@PolicyId;", new { source.TenantId, source.PolicyId, termId, zone = i == 0 ? "America/New_York" : "America/Los_Angeles" });
            }
            var request = new InitiateEligibleRenewalsRequest(null, "Manual", null, 500);
            Assert.Equal(1, (await repository.InitiateEligibleAsync(request)).CreatedCases);
            Assert.Equal(0, await cn.QuerySingleAsync<int>("SELECT COUNT(*) FROM Renewal.RetentionCase WHERE SourcePolicyTermId=@term AND IsDeleted=0;", new { term = terms[1] }));
            clock.Now = new DateTimeOffset(2026, 3, 8, 8, 30, 0, TimeSpan.Zero);
            Assert.Equal(1, (await repository.InitiateEligibleAsync(request)).CreatedCases);
            Assert.Equal(0, (await repository.InitiateEligibleAsync(request)).CreatedCases);
            for (var i = 0; i < sources.Length; i++)
            {
                var row = await cn.QuerySingleAsync<CaseScope>("SELECT TenantId,PolicyId,NextActionDueDate FROM Renewal.RetentionCase WHERE SourcePolicyTermId=@term AND IsDeleted=0;", new { term = terms[i] });
                Assert.Equal(sources[i].TenantId, row.TenantId);
                Assert.Equal(sources[i].PolicyId, row.PolicyId);
                Assert.Equal(new DateTime(2026, 3, 15), row.NextActionDueDate);
            }
            return await Task.FromException<bool>(new InvalidOperationException(marker));
        }, CancellationToken.None));
        Assert.Equal(marker, error.Message);
    }

    private sealed class CaseScope
    {
        public Guid TenantId { get; set; }
        public Guid PolicyId { get; set; }
        public DateTime NextActionDueDate { get; set; }
    }

    private sealed class Source
    {
        public Guid TenantId { get; set; }
        public Guid PolicyId { get; set; }
    }
    private sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 2, 0, 30, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
