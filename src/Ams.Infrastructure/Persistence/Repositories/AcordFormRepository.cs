using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Documents;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class AcordFormRepository : IAcordFormRepository
{
    private const string SelectColumns = @"
        AcordFormId, TenantId, FormNumber, FormName, LineOfBusiness, Edition, Status,
        PolicyNumber, AiPrefilled, PrefillFieldCount, PrefillConfidence, OwnerName,
        Description, LastModifiedDateUtc, CreatedDateUtc";

    private readonly ISqlConnectionFactory _connectionFactory;

    public AcordFormRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    public async Task<IReadOnlyList<string>> GetActiveLinesOfBusinessAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT DISTINCT LobName FROM Agency.LineOfBusiness
            WHERE TenantId = @TenantId AND IsActive = 1 AND IsDeleted = 0
              AND LEN(LTRIM(RTRIM(LobName))) BETWEEN 1 AND 100
            ORDER BY LobName;
            """;
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return (await cn.QueryAsync<string>(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: cancellationToken))).AsList();
    }

    public async Task<IReadOnlyList<AcordFormDto>> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = $@"
SELECT {SelectColumns}
FROM DMS.AcordForm
WHERE TenantId = @TenantId AND IsDeleted = 0
ORDER BY FormNumber, FormName;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var result = await cn.QueryAsync<AcordFormDto>(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: cancellationToken));
        return result.AsList();
    }

    public async Task<AcordFormDto?> GetByIdAsync(Guid tenantId, Guid acordFormId, CancellationToken cancellationToken = default)
    {
        const string sql = $@"
SELECT {SelectColumns}
FROM DMS.AcordForm
WHERE TenantId = @TenantId AND AcordFormId = @AcordFormId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.QuerySingleOrDefaultAsync<AcordFormDto>(new CommandDefinition(sql, new { TenantId = tenantId, AcordFormId = acordFormId }, cancellationToken: cancellationToken));
    }

    public async Task<Guid> CreateAsync(CreateAcordFormRequest request, CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid();
        const string sql = @"
INSERT INTO DMS.AcordForm
    (AcordFormId, TenantId, FormNumber, FormName, LineOfBusiness, Edition, Status, PolicyNumber, AiPrefilled, PrefillFieldCount, PrefillConfidence, OwnerName, Description, LastModifiedDateUtc, CreatedDateUtc, CreatedByUserId, IsDeleted)
VALUES
    (@AcordFormId, @TenantId, @FormNumber, @FormName, @LineOfBusiness, @Edition, @Status, @PolicyNumber, @AiPrefilled, @PrefillFieldCount, @PrefillConfidence, @OwnerName, @Description, SYSUTCDATETIME(), SYSUTCDATETIME(), @CreatedByUserId, 0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            AcordFormId = id,
            request.TenantId,
            request.FormNumber,
            request.FormName,
            request.LineOfBusiness,
            request.Edition,
            request.Status,
            request.PolicyNumber,
            request.AiPrefilled,
            request.PrefillFieldCount,
            request.PrefillConfidence,
            request.OwnerName,
            request.Description,
            request.CreatedByUserId
        }, cancellationToken: cancellationToken));
        return id;
    }

    public async Task<bool> UpdateStatusAsync(Guid tenantId, UpdateAcordFormStatusRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
UPDATE DMS.AcordForm
SET Status = @Status,
    LastModifiedDateUtc = SYSUTCDATETIME(),
    ModifiedDateUtc = SYSUTCDATETIME(),
    ModifiedByUserId = @ModifiedByUserId
WHERE TenantId = @TenantId AND AcordFormId = @AcordFormId AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.ExecuteAsync(new CommandDefinition(sql, new { TenantId = tenantId, request.AcordFormId, request.Status, request.ModifiedByUserId }, cancellationToken: cancellationToken)) > 0;
    }
}
