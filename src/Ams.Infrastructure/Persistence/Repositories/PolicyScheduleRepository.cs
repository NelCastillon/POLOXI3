using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Text.Json;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.PolicyLifecycle;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Microsoft.Data.SqlClient;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class PolicyScheduleRepository(ISqlConnectionFactory factory) : IPolicyScheduleRepository
{
    public async Task<int> ImportAsync(PolicyScheduleImportRequest request, Guid? actor, CancellationToken cancellationToken = default)
    {
        if (!request.ConfirmVerifiedSource || !actor.HasValue) throw new ValidationException("Explicit approval by an authenticated verifier is required.");
        var rows = PolicyScheduleImport.Parse(request);
        using var connection = await PromotionTransaction.OpenIndependentAsync(factory, cancellationToken);
        using var transaction = (SqlTransaction)connection.BeginTransaction(IsolationLevel.Serializable);
        var scoped = new PolicyScheduleRepository(new ImportConnectionFactory(transaction));
        try
        {
            foreach (var row in rows)
                if (row is PolicyReinsuranceRecord r) await scoped.SaveReinsuranceAsync(r, actor, cancellationToken);
                else await scoped.SaveLocationAsync((PolicyLocationRecord)row, actor, cancellationToken);
            transaction.Commit();
            return rows.Count;
        }
        catch { transaction.Rollback(); throw; }
    }

    private sealed class ImportConnectionFactory(SqlTransaction transaction) : ISqlConnectionFactory
    {
        public Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IDbConnection>(new PromotionTransaction.ConnectionLease(transaction));
    }
    public async Task<PolicySchedulesDto?> GetAsync(Guid tenantId, Guid policyId, CancellationToken cancellationToken = default)
    {
        using var connection = await factory.CreateOpenConnectionAsync(cancellationToken);
        if (!await connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM Submissions.BoundPolicy WHERE TenantId=@tenantId AND PolicyId=@policyId AND IsDeleted=0) THEN 1 ELSE 0 END AS BIT);", new { tenantId, policyId }, cancellationToken: cancellationToken))) return null;
        using var reader = await connection.QueryMultipleAsync(new CommandDefinition("SELECT * FROM Policy.PolicyLocation WHERE TenantId=@tenantId AND PolicyId=@policyId AND IsDeleted=0 ORDER BY LocationNumber; SELECT * FROM Policy.PolicyReinsurance WHERE TenantId=@tenantId AND PolicyId=@policyId AND IsDeleted=0 ORDER BY EffectiveDate DESC,AgreementReference;", new { tenantId, policyId }, cancellationToken: cancellationToken));
        var result = new PolicySchedulesDto { Locations = (await reader.ReadAsync<PolicyLocationRecord>()).ToArray(), Reinsurance = (await reader.ReadAsync<PolicyReinsuranceRecord>()).ToArray() };
        reader.Dispose();
        result.Countries = (await connection.QueryAsync<PolicyScheduleOption>(new CommandDefinition("SELECT CountryCode AS Code,CountryName AS Name FROM Master.Country WHERE IsActive=1 ORDER BY CountryName;", cancellationToken: cancellationToken))).ToArray();
        result.Currencies = (await connection.QueryAsync<PolicyScheduleOption>(new CommandDefinition("SELECT CurrencyCode AS Code,CurrencyName AS Name FROM Master.Currency WHERE IsActive=1 ORDER BY CurrencyName;", cancellationToken: cancellationToken))).ToArray();
        return result;
    }

    public Task<Guid> SaveLocationAsync(PolicyLocationRecord request, Guid? actor, CancellationToken cancellationToken = default)
        => SaveAsync(request, request.PolicyLocationId, false, actor, cancellationToken);

    public Task<Guid> SaveReinsuranceAsync(PolicyReinsuranceRecord request, Guid? actor, CancellationToken cancellationToken = default)
        => SaveAsync(request, request.PolicyReinsuranceId, true, actor, cancellationToken);

    private async Task<Guid> SaveAsync(PolicyScheduleRecord request, Guid id, bool reinsurance, Guid? actor, CancellationToken cancellationToken)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        if (request.IsDeleted) throw new ValidationException("Use the confirmed removal action to delete a schedule record.");
        if (id != Guid.Empty && request.RowVersion.Length != 8) throw new ValidationException("The original record version is required for edits.");
        var table = reinsurance ? "Policy.PolicyReinsurance" : "Policy.PolicyLocation";
        var key = reinsurance ? "PolicyReinsuranceId" : "PolicyLocationId";
        string[] columns = reinsurance
            ? ["AgreementReference", "ReinsurerName", "EffectiveDate", "ExpirationDate", "CurrencyCode", "CededSharePercent", "CededPremium", "AttachmentAmount", "LimitAmount", "Notes"]
            : ["LocationNumber", "Description", "AddressLine1", "AddressLine2", "City", "StateProvince", "PostalCode", "CountryCode"];
        using var connection = await factory.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        try
        {
            await RequirePolicyAsync(connection, transaction, request.TenantId, request.PolicyId, cancellationToken);
            var before = id == Guid.Empty ? null : await connection.QuerySingleOrDefaultAsync(new CommandDefinition($"SELECT * FROM {table} WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND {key}=@id AND IsDeleted=0;", new { request.TenantId, request.PolicyId, id }, transaction, cancellationToken: cancellationToken));
            if (id != Guid.Empty && before is null) throw new InvalidOperationException("Schedule record was not found in this policy.");
            if (request.SourceDocumentId.HasValue)
            {
                if (!actor.HasValue) throw new ValidationException("An authenticated verifier is required for imports.");
                if (!await connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM DMS.Document WHERE TenantId=@TenantId AND DocumentId=@SourceDocumentId AND EntityId=@PolicyId AND EntityName IN(N'Policy',N'Submissions.BoundPolicy') AND IsDeleted=0) THEN 1 ELSE 0 END AS BIT);", request, transaction, cancellationToken: cancellationToken)))
                    throw new ValidationException("The source document must belong to this tenant and policy.");
            }
            var parameters = new DynamicParameters(request);
            var creating = id == Guid.Empty;
            if (creating) id = Guid.NewGuid();
            parameters.Add("id", id);
            parameters.Add("actor", actor);
            parameters.Add("verifiedAt", request.SourceDocumentId.HasValue ? DateTime.UtcNow : (DateTime?)null);
            parameters.Add("verifier", request.SourceDocumentId.HasValue ? actor : null);
            parameters.Add("sourceReferenceValue", request.SourceDocumentId.HasValue ? request.SourceReference : null);
            var sql = creating
                ? $"INSERT {table}({key},TenantId,PolicyId,{string.Join(',', columns)},SourceDocumentId,SourceReference,VerifiedDateUtc,VerifiedByUserId,CreatedByUserId) VALUES(@id,@TenantId,@PolicyId,{string.Join(',', columns.Select(x => '@' + x))},@SourceDocumentId,@sourceReferenceValue,@verifiedAt,@verifier,@actor);"
                : $"UPDATE {table} SET {string.Join(',', columns.Select(x => x + "=@" + x))},SourceDocumentId=@SourceDocumentId,SourceReference=@sourceReferenceValue,VerifiedDateUtc=@verifiedAt,VerifiedByUserId=@verifier,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@actor WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND {key}=@id AND RowVersion=@RowVersion AND IsDeleted=0;";
            if (await connection.ExecuteAsync(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken)) != 1) throw new DBConcurrencyException("The record changed. Reload before saving.");
            var after = await connection.QuerySingleAsync(new CommandDefinition($"SELECT * FROM {table} WHERE TenantId=@TenantId AND {key}=@id;", parameters, transaction, cancellationToken: cancellationToken));
            await AuditAsync(connection, transaction, request.TenantId, request.PolicyId, id, key, "Save", before, after, actor, cancellationToken);
            transaction.Commit();
            return id;
        }
        catch { transaction.Rollback(); throw; }
    }

    public async Task DeleteAsync(Guid id, bool reinsurance, DeletePolicyScheduleRequest request, Guid? actor, CancellationToken cancellationToken = default)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        if (!request.ConfirmRemoval || id == Guid.Empty) throw new ValidationException("Confirm removal before deleting a schedule record.");
        var table = reinsurance ? "Policy.PolicyReinsurance" : "Policy.PolicyLocation";
        var key = reinsurance ? "PolicyReinsuranceId" : "PolicyLocationId";
        using var connection = await factory.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        try
        {
            await RequirePolicyAsync(connection, transaction, request.TenantId, request.PolicyId, cancellationToken);
            var parameters = new { request.TenantId, request.PolicyId, request.RowVersion, id, actor };
            var before = await connection.QuerySingleOrDefaultAsync(new CommandDefinition($"SELECT * FROM {table} WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND {key}=@id AND IsDeleted=0;", parameters, transaction, cancellationToken: cancellationToken));
            if (before is null) throw new InvalidOperationException("Schedule record was not found in this policy.");
            if (await connection.ExecuteAsync(new CommandDefinition($"UPDATE {table} SET IsDeleted=1,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@actor WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND {key}=@id AND RowVersion=@RowVersion AND IsDeleted=0;", parameters, transaction, cancellationToken: cancellationToken)) != 1) throw new DBConcurrencyException("The record changed. Reload before removing it.");
            await AuditAsync(connection, transaction, request.TenantId, request.PolicyId, id, key, "Delete", before, null, actor, cancellationToken);
            transaction.Commit();
        }
        catch { transaction.Rollback(); throw; }
    }

    private static async Task RequirePolicyAsync(IDbConnection connection, IDbTransaction transaction, Guid tenantId, Guid policyId, CancellationToken cancellationToken)
    {
        if (!await connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM Submissions.BoundPolicy WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND PolicyId=@policyId AND IsDeleted=0) THEN 1 ELSE 0 END AS BIT);", new { tenantId, policyId }, transaction, cancellationToken: cancellationToken))) throw new InvalidOperationException("Policy was not found in this tenant.");
    }

    private static Task AuditAsync(IDbConnection connection, IDbTransaction transaction, Guid tenantId, Guid policyId, Guid id, string entityType, string actionCode, object? before, object? after, Guid? actor, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition("INSERT Policy.PolicyAuditEvent(PolicyAuditEventId,TenantId,PolicyId,EntityId,EntityType,ActionCode,SourceCode,BeforeJson,AfterJson,UserId,CreatedByUserId) VALUES(NEWID(),@tenantId,@policyId,@id,@entityType,@actionCode,N'PolicySchedule',@beforeJson,@afterJson,@actor,@actor);", new { tenantId, policyId, id, entityType, actionCode, beforeJson = before is null ? null : JsonSerializer.Serialize(before), afterJson = after is null ? null : JsonSerializer.Serialize(after), actor }, transaction, cancellationToken: cancellationToken));
}
