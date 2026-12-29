using System.Data;
using System.Text.Json;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Ams.Application.Tests;

public sealed class PolicyIntegritySqlIntegrationTests
{
    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task ServicingWorkspace_MatchesPersistedSchedulesAndRejectsForeignTenants()
    {
        SqlMapper.AddTypeHandler(new Ams.Infrastructure.Persistence.TypeHandlers.DateOnlyTypeHandler());
        var connectionString = SqlIntegrationConnection.GetRequired();
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        var policies = (await connection.QueryAsync<PolicyKey>("SELECT TenantId,PolicyId FROM Submissions.BoundPolicy WHERE IsDeleted=0;")).AsList();
        Assert.NotEmpty(policies);
        var factory = new ConnectionFactory(connectionString);
        var servicing = new PolicyLifecycleRepository(factory);
        var submissions = new SubmissionRepository(factory);
        foreach (var key in policies)
        {
            var workspace = await servicing.GetWorkspaceAsync(key.TenantId, key.PolicyId);
            Assert.NotNull(workspace);
            Assert.Equal(key.PolicyId, workspace.PolicyId);
            Assert.Equal(key.TenantId, workspace.TenantId);
            var expectedVehicles = await connection.QueryAsync<PolicyServicingVehicleDto>("SELECT PolicyVehicleId,TenantId,PolicyId,Vin,ModelYear,Make,Model,UsageCode,GaragingAddress FROM Policy.PolicyVehicle WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND IsDeleted=0 ORDER BY PolicyVehicleId;", key);
            var expectedDrivers = await connection.QueryAsync<PolicyServicingDriverDto>("SELECT PolicyDriverId,TenantId,PolicyId,DriverName,LicenseNumber,LicenseState,BirthDate,IsExcluded FROM Policy.PolicyDriver WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND IsDeleted=0 ORDER BY PolicyDriverId;", key);
            Assert.Equal(JsonSerializer.Serialize(expectedVehicles), JsonSerializer.Serialize(workspace.Vehicles.OrderBy(x => x.PolicyVehicleId)));
            Assert.Equal(JsonSerializer.Serialize(expectedDrivers), JsonSerializer.Serialize(workspace.Drivers.OrderBy(x => x.PolicyDriverId)));
            Assert.All(workspace.Activities, row => { Assert.Equal(key.PolicyId, row.PolicyId); Assert.Equal(key.TenantId, row.TenantId); });
            Assert.All(workspace.Tasks, row => { Assert.Equal(key.PolicyId, row.PolicyId); Assert.Equal(key.TenantId, row.TenantId); });
            Assert.All(workspace.Timeline, row => { Assert.Equal(key.PolicyId, row.PolicyId); Assert.Equal(key.TenantId, row.TenantId); });
            var termIds = await connection.QueryAsync<Guid>("SELECT PolicyTermHistoryId FROM Policy.PolicyTermHistory WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND IsDeleted=0;", key);
            Assert.Equal(termIds.Order(), workspace.TermHistory.Select(x => x.PolicyTermHistoryId).Order());
            var register = await submissions.GetPolicyByIdAsync(key.TenantId, key.PolicyId);
            Assert.NotNull(register);
            Assert.Equal(key.PolicyId, register.PolicyId);
            var foreignTenant = Guid.NewGuid();
            Assert.Null(await servicing.GetWorkspaceAsync(foreignTenant, key.PolicyId));
            Assert.Null(await submissions.GetPolicyByIdAsync(foreignTenant, key.PolicyId));
        }
    }

    private sealed record PolicyKey(Guid TenantId, Guid PolicyId);
    private sealed class ConnectionFactory(string connectionString) : ISqlConnectionFactory
    {
        public async Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default)
        {
            var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
    }
}
