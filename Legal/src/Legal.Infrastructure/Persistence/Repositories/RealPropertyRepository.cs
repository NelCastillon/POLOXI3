using System.Data;
using System.ComponentModel.DataAnnotations;
using Dapper;
using Legal.Application.Abstractions.Persistence;
using Legal.Application.Features.Intelligence.Decision;

namespace Legal.Infrastructure.Persistence.Repositories;

public sealed class RealPropertyRepository(ISqlConnectionFactory connectionFactory) : IRealPropertyRepository
{
    private static async Task<string?> RequireMatterAsync(IDbConnection connection, Guid tenantId, Guid matterId, CancellationToken token, IDbTransaction? transaction = null)
    {
        var row = await connection.QuerySingleOrDefaultAsync<MatterScope>(new CommandDefinition("""
            SELECT s.Code AS SubtypeCode FROM POLOXI.Legal_DecisionMatter m
            JOIN POLOXI.Legal_MatterType t ON t.MatterTypeId=m.MatterTypeId AND t.IsDeleted=0 AND t.Code=N'REAL_PROPERTY'
            LEFT JOIN POLOXI.Legal_MatterSubtype s ON s.MatterSubtypeId=m.MatterSubtypeId AND s.MatterTypeId=t.MatterTypeId
                AND s.IsDeleted=0 AND (s.TenantId=@TenantId OR s.TenantId IS NULL)
            WHERE m.DecisionMatterId=@MatterId AND m.TenantId=@TenantId AND m.IsDeleted=0;
            """, new { TenantId = tenantId, MatterId = matterId }, transaction, cancellationToken: token));
        if (row is null) throw new KeyNotFoundException("Real Property matter not found in the authenticated tenant.");
        return row.SubtypeCode;
    }

    public async Task<RealPropertyConfiguration> GetConfigurationAsync(Guid tenantId, Guid matterId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var subtype = await RequireMatterAsync(connection, tenantId, matterId, cancellationToken);
        var configuration=await LoadConfigurationAsync(connection, tenantId, subtype, cancellationToken);
        var sources=await connection.QueryAsync<RealPropertySourceDto>(new CommandDefinition("""
            SELECT v.LegalDocumentVersionId AS SourceVersionId,CAST(NULL AS UNIQUEIDENTIFIER) AS SourcePassageId,d.FileName,v.VersionNumber,CAST(NULL AS INT) AS PageNumber,CAST(NULL AS NVARCHAR(1000)) AS SectionPath
            FROM POLOXI.Legal_MatterDocument d JOIN POLOXI.Legal_MatterDocumentVersion v ON v.LegalDocumentId=d.LegalDocumentId AND v.TenantId=d.TenantId
            WHERE d.TenantId=@TenantId AND d.DecisionMatterId=@MatterId AND d.IsDeleted=0 AND v.IsDeleted=0
            UNION ALL
            SELECT v.LegalDocumentVersionId,x.LegalDocumentPassageId,d.FileName,v.VersionNumber,x.PageNumber,x.SectionPath
            FROM POLOXI.Legal_MatterDocument d JOIN POLOXI.Legal_MatterDocumentVersion v ON v.LegalDocumentId=d.LegalDocumentId AND v.TenantId=d.TenantId
            JOIN POLOXI.Legal_DocumentPassage x ON x.LegalDocumentVersionId=v.LegalDocumentVersionId AND x.TenantId=v.TenantId
            WHERE d.TenantId=@TenantId AND d.DecisionMatterId=@MatterId AND d.IsDeleted=0 AND v.IsDeleted=0 AND x.IsDeleted=0
            ORDER BY FileName,VersionNumber,PageNumber;
            """,new{TenantId=tenantId,MatterId=matterId},cancellationToken:cancellationToken));
        return configuration with {Sources=sources.ToList()};
    }

    private static async Task<RealPropertyConfiguration> LoadConfigurationAsync(IDbConnection connection, Guid tenantId, string? subtype, CancellationToken token, IDbTransaction? transaction = null)
    {
        using var rows = await connection.QueryMultipleAsync(new CommandDefinition("""
            SELECT * FROM POLOXI.Legal_RPSection WHERE IsDeleted=0 AND (TenantId IS NULL OR TenantId=@TenantId)
              AND (SubtypeCode IS NULL OR SubtypeCode=@Subtype OR SubtypeCode=N'*' OR @Subtype IS NULL) ORDER BY SortOrder,Name;
            SELECT f.* FROM POLOXI.Legal_RPField f JOIN POLOXI.Legal_RPSection s ON s.SectionCode=f.SectionCode
              WHERE f.IsDeleted=0 AND s.IsDeleted=0 AND (f.TenantId IS NULL OR f.TenantId=@TenantId)
              AND (s.TenantId IS NULL OR s.TenantId=@TenantId) AND (s.SubtypeCode IS NULL OR s.SubtypeCode=@Subtype OR s.SubtypeCode=N'*' OR @Subtype IS NULL) ORDER BY f.SortOrder,f.Name;
            WITH options AS (SELECT o.*, ROW_NUMBER() OVER(PARTITION BY o.FieldCode,o.Code
              ORDER BY CASE WHEN o.TenantId=@TenantId THEN 0 ELSE 1 END) AS Preference
              FROM POLOXI.Legal_RPOption o WHERE o.IsDeleted=0 AND (o.TenantId IS NULL OR o.TenantId=@TenantId))
            SELECT * FROM options WHERE Preference=1 ORDER BY SortOrder,Name;
            SELECT c.ContractCode,c.ContractKind,c.Name,c.Description,c.DecisionQuestion,c.SortOrder FROM POLOXI.Legal_DecisionDomainPackDecisionContract c
            JOIN POLOXI.Legal_DecisionDomainPack p ON p.DecisionDomainPackId=c.DecisionDomainPackId
            WHERE p.PackCode=N'REAL_PROPERTY' AND p.IsDeleted=0 AND c.IsDeleted=0 AND c.IsActive=1
              AND (p.TenantId IS NULL OR p.TenantId=@TenantId) AND (c.TenantId IS NULL OR c.TenantId=@TenantId)
              AND EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainPackOutcomeCandidate o WHERE o.DecisionDomainPackId=p.DecisionDomainPackId
                AND o.DecisionContractCode=c.ContractCode AND o.IsDeleted=0 AND o.IsActive=1 AND (o.TenantId IS NULL OR o.TenantId=@TenantId)
                AND (o.MatterTypeCode IS NULL OR o.MatterTypeCode=@Subtype OR @Subtype IS NULL))
              ORDER BY c.SortOrder,CASE WHEN c.TenantId=@TenantId THEN 0 ELSE 1 END,CASE WHEN p.TenantId=@TenantId THEN 0 ELSE 1 END,c.ContractCode;
            """, new { TenantId = tenantId, Subtype = subtype }, transaction, cancellationToken: token));
        var configuration=new RealPropertyConfiguration((await rows.ReadAsync<RealPropertySectionDto>()).ToList(), (await rows.ReadAsync<RealPropertyFieldDto>()).ToList(), (await rows.ReadAsync<RealPropertyOptionDto>()).ToList());
        return configuration with { DecisionContracts=(await rows.ReadAsync<DecisionDomainPackDecisionContractDto>()).GroupBy(c=>c.ContractCode).Select(g=>g.First()).ToList() };
    }

    public async Task<RealPropertyProfileDto?> GetProfileAsync(Guid tenantId, Guid matterId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var subtype=await RequireMatterAsync(connection, tenantId, matterId, cancellationToken);
        using var rows = await connection.QueryMultipleAsync(new CommandDefinition("""
            SELECT * FROM POLOXI.Legal_RPProfile WHERE TenantId=@TenantId AND MatterId=@MatterId AND IsDeleted=0;
            SELECT r.*,s.SubtypeCode AS SectionSubtypeCode FROM POLOXI.Legal_RPRecord r JOIN POLOXI.Legal_RPProfile p ON p.TenantId=r.TenantId AND p.ProfileId=r.ProfileId
              JOIN POLOXI.Legal_RPSection s ON s.SectionCode=r.SectionCode
              WHERE p.TenantId=@TenantId AND p.MatterId=@MatterId AND p.IsDeleted=0 AND r.IsDeleted=0 ORDER BY r.CreatedDateUtc,r.RecordId;
            SELECT v.* FROM POLOXI.Legal_RPValue v JOIN POLOXI.Legal_RPRecord r ON r.TenantId=v.TenantId AND r.RecordId=v.RecordId
              JOIN POLOXI.Legal_RPProfile p ON p.TenantId=r.TenantId AND p.ProfileId=r.ProfileId
              WHERE p.TenantId=@TenantId AND p.MatterId=@MatterId AND p.IsDeleted=0 AND r.IsDeleted=0 AND v.IsDeleted=0;
            """, new { TenantId = tenantId, MatterId = matterId }, cancellationToken: cancellationToken));
        var profile = await rows.ReadSingleOrDefaultAsync<RealPropertyProfileDto>();
        var records = (await rows.ReadAsync<RealPropertyRecordDto>()).ToList();
        var values = (await rows.ReadAsync<RealPropertyValueDto>()).ToLookup(v => v.RecordId);
        return profile is null ? null : profile with { Records = records.Select(r => r with { Values = values[r.RecordId].ToList(), RequiresScopeReview=RealPropertyScope.RequiresReview(r.SectionSubtypeCode,subtype) }).ToList() };
    }

    private static async Task<Guid> EnsureProfileAsync(IDbConnection connection, IDbTransaction transaction, Guid tenantId, Guid userId, Guid matterId, CancellationToken token)
    {
        var id = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT ProfileId FROM POLOXI.Legal_RPProfile WITH(UPDLOCK,HOLDLOCK)
              WHERE TenantId=@TenantId AND MatterId=@MatterId AND IsDeleted=0;
            """, new { TenantId = tenantId, MatterId = matterId }, transaction, cancellationToken: token));
        if (id.HasValue) return id.Value;
        id = Guid.NewGuid();
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT POLOXI.Legal_RPProfile(ProfileId,MatterId,TenantId,CreatedByUserId) VALUES(@Id,@MatterId,@TenantId,@UserId);
            """, new { Id = id, MatterId = matterId, TenantId = tenantId, UserId = userId }, transaction, cancellationToken: token));
        return id.Value;
    }

    public async Task SaveSummaryAsync(Guid tenantId, Guid userId, Guid matterId, SaveRealPropertySummaryRequest request, CancellationToken cancellationToken = default)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        var subtype=await RequireMatterAsync(connection, tenantId, matterId, cancellationToken, transaction);
        var configuration=await LoadConfigurationAsync(connection,tenantId,subtype,cancellationToken,transaction);
        if(!string.IsNullOrWhiteSpace(request.DecisionContractCode)&&!configuration.DecisionContracts.Any(c=>c.ContractCode==request.DecisionContractCode))
            throw new ValidationException("Select an available decision question for this matter subtype.");
        var existingVersion=await connection.QuerySingleOrDefaultAsync<byte[]>(new CommandDefinition("SELECT RowVersion FROM POLOXI.Legal_RPProfile WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND MatterId=@MatterId AND IsDeleted=0",new{TenantId=tenantId,MatterId=matterId},transaction,cancellationToken:cancellationToken));
        if(existingVersion is not null && (request.ExpectedVersion is null || !existingVersion.SequenceEqual(request.ExpectedVersion)) || existingVersion is null && request.ExpectedVersion is { Length: > 0 })
            throw new RealPropertyConflictException("Profile changed. Refresh and review the current data before saving.");
        var profile = await EnsureProfileAsync(connection, transaction, tenantId, userId, matterId, cancellationToken);
        var before=existingVersion is null ? null : await SnapshotAsync(connection,transaction,tenantId,profile,null,cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE POLOXI.Legal_RPProfile SET Summary=@Summary,DecisionContractCode=@DecisionContractCode,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId
              WHERE ProfileId=@ProfileId AND TenantId=@TenantId AND IsDeleted=0;
            """, new { request.Summary, request.DecisionContractCode, ProfileId = profile, TenantId = tenantId, UserId = userId }, transaction, cancellationToken: cancellationToken));
        await WriteChangeAsync(connection,transaction,tenantId,userId,profile,null,"SUMMARY",before,cancellationToken);
        transaction.Commit();
    }

    public async Task<Guid> SaveRecordAsync(Guid tenantId, Guid userId, Guid matterId, SaveRealPropertyRecordRequest request, CancellationToken cancellationToken = default)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        var subtype = await RequireMatterAsync(connection, tenantId, matterId, cancellationToken, transaction);
        var config = await LoadConfigurationAsync(connection, tenantId, subtype, cancellationToken, transaction);
        var errors = RealPropertyRecordValidation.Validate(request, config);
        if (errors.Count > 0) throw new ValidationException(string.Join(" ", errors));
        if(request.SourcePassageId.HasValue && !request.SourceVersionId.HasValue)throw new ValidationException("Select a document version before a passage.");
        if(request.SourceVersionId.HasValue && await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM POLOXI.Legal_MatterDocumentVersion v JOIN POLOXI.Legal_MatterDocument d ON d.TenantId=v.TenantId AND d.LegalDocumentId=v.LegalDocumentId
            WHERE v.TenantId=@TenantId AND d.DecisionMatterId=@MatterId AND v.LegalDocumentVersionId=@SourceVersionId AND v.IsDeleted=0 AND d.IsDeleted=0
            AND (@SourcePassageId IS NULL OR EXISTS(SELECT 1 FROM POLOXI.Legal_DocumentPassage x WHERE x.TenantId=v.TenantId AND x.LegalDocumentVersionId=v.LegalDocumentVersionId AND x.LegalDocumentPassageId=@SourcePassageId AND x.IsDeleted=0));
            """,new{TenantId=tenantId,MatterId=matterId,request.SourceVersionId,request.SourcePassageId},transaction,cancellationToken:cancellationToken))!=1)throw new ValidationException("Source must belong to this tenant, matter and document version.");
        var profile = await EnsureProfileAsync(connection, transaction, tenantId, userId, matterId, cancellationToken);
        var id = request.RecordId ?? Guid.NewGuid();
        string? before=null;
        if (request.RecordId.HasValue)
        {
            await CheckRecordVersionAsync(connection,transaction,tenantId,profile,id,request.ExpectedVersion,cancellationToken);
            before=await SnapshotAsync(connection,transaction,tenantId,profile,id,cancellationToken);
            var affected = await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE POLOXI.Legal_RPRecord SET Title=@Title,SourceReference=@SourceReference,SourceVersionId=@SourceVersionId,SourcePassageId=@SourcePassageId,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId
                  WHERE RecordId=@Id AND ProfileId=@ProfileId AND TenantId=@TenantId AND SectionCode=@SectionCode AND IsDeleted=0;
                """, new { Id = id, ProfileId = profile, TenantId = tenantId, UserId = userId, request.Title, request.SourceReference, request.SourceVersionId,request.SourcePassageId,request.SectionCode }, transaction, cancellationToken: cancellationToken));
            if (affected != 1) throw new KeyNotFoundException("Record not found in this matter and section.");
            await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE POLOXI.Legal_RPValue SET IsDeleted=1,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId
                  WHERE TenantId=@TenantId AND RecordId=@Id AND IsDeleted=0;
                """, new { TenantId = tenantId, Id = id, UserId = userId }, transaction, cancellationToken: cancellationToken));
        }
        else await connection.ExecuteAsync(new CommandDefinition("""
            INSERT POLOXI.Legal_RPRecord(RecordId,ProfileId,SectionCode,Title,SourceReference,SourceVersionId,SourcePassageId,TenantId,CreatedByUserId)
            VALUES(@Id,@ProfileId,@SectionCode,@Title,@SourceReference,@SourceVersionId,@SourcePassageId,@TenantId,@UserId);
            """, new { Id = id, ProfileId = profile, request.SectionCode, request.Title, request.SourceReference,request.SourceVersionId,request.SourcePassageId, TenantId = tenantId, UserId = userId }, transaction, cancellationToken: cancellationToken));
        foreach (var value in request.Values)
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT POLOXI.Legal_RPValue(ValueId,RecordId,FieldCode,TextValue,DateValue,NumberValue,TenantId,CreatedByUserId)
                VALUES(@ValueId,@RecordId,@FieldCode,@TextValue,@DateValue,@NumberValue,@TenantId,@UserId);
                """, new { ValueId = Guid.NewGuid(), RecordId = id, value.FieldCode, value.TextValue, value.DateValue, value.NumberValue, TenantId = tenantId, UserId = userId }, transaction, cancellationToken: cancellationToken));
        await TouchProfileAsync(connection, transaction, tenantId, userId, profile, cancellationToken);
        await WriteChangeAsync(connection,transaction,tenantId,userId,profile,id,request.RecordId.HasValue ? "RECORD_UPDATED" : "RECORD_CREATED",before,cancellationToken);
        transaction.Commit();
        return id;
    }

    public async Task DeleteRecordAsync(Guid tenantId, Guid userId, Guid matterId, Guid recordId, CancellationToken cancellationToken = default, byte[]? expectedVersion = null)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        await RequireMatterAsync(connection, tenantId, matterId, cancellationToken, transaction);
        var profile = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT r.ProfileId FROM POLOXI.Legal_RPRecord r JOIN POLOXI.Legal_RPProfile p ON p.TenantId=r.TenantId AND p.ProfileId=r.ProfileId
            WHERE r.TenantId=@TenantId AND r.RecordId=@RecordId AND p.MatterId=@MatterId AND r.IsDeleted=0 AND p.IsDeleted=0;
            """, new { TenantId = tenantId, RecordId = recordId, MatterId = matterId }, transaction, cancellationToken: cancellationToken));
        if (!profile.HasValue) throw new KeyNotFoundException("Record not found in this matter.");
        await CheckRecordVersionAsync(connection,transaction,tenantId,profile.Value,recordId,expectedVersion,cancellationToken);
        var before=await SnapshotAsync(connection,transaction,tenantId,profile.Value,recordId,cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE POLOXI.Legal_RPValue SET IsDeleted=1,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND RecordId=@RecordId AND IsDeleted=0;
            UPDATE POLOXI.Legal_RPRecord SET IsDeleted=1,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId WHERE TenantId=@TenantId AND RecordId=@RecordId AND IsDeleted=0;
            """, new { TenantId = tenantId, RecordId = recordId, UserId = userId }, transaction, cancellationToken: cancellationToken));
        await TouchProfileAsync(connection, transaction, tenantId, userId, profile.Value, cancellationToken);
        await WriteChangeAsync(connection,transaction,tenantId,userId,profile.Value,recordId,"RECORD_REMOVED",before,cancellationToken);
        transaction.Commit();
    }

    private static Task<int> TouchProfileAsync(IDbConnection connection, IDbTransaction transaction, Guid tenantId, Guid userId, Guid profileId, CancellationToken token) => connection.ExecuteAsync(new CommandDefinition("""
        UPDATE POLOXI.Legal_RPProfile SET ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@UserId
        WHERE TenantId=@TenantId AND ProfileId=@ProfileId AND IsDeleted=0;
        """, new { TenantId = tenantId, UserId = userId, ProfileId = profileId }, transaction, cancellationToken: token));

    private sealed record MatterScope { public string? SubtypeCode { get; init; } }
    public async Task<IReadOnlyList<RealPropertyChangeDto>> GetChangesAsync(Guid tenantId, Guid matterId, CancellationToken cancellationToken = default)
    {
        using var connection=await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await RequireMatterAsync(connection,tenantId,matterId,cancellationToken);
        return (await connection.QueryAsync<RealPropertyChangeDto>(new CommandDefinition("""
            SELECT c.* FROM POLOXI.Legal_RPChange c JOIN POLOXI.Legal_RPProfile p ON p.TenantId=c.TenantId AND p.ProfileId=c.ProfileId
            WHERE p.TenantId=@TenantId AND p.MatterId=@MatterId ORDER BY c.CreatedDateUtc DESC,c.ChangeId;
            """,new{TenantId=tenantId,MatterId=matterId},cancellationToken:cancellationToken))).ToList();
    }

    private static async Task CheckRecordVersionAsync(IDbConnection connection,IDbTransaction transaction,Guid tenantId,Guid profileId,Guid recordId,byte[]? expected,CancellationToken token)
    {
        var version=await connection.QuerySingleOrDefaultAsync<byte[]>(new CommandDefinition("""
            SELECT RowVersion FROM POLOXI.Legal_RPRecord WITH(UPDLOCK,HOLDLOCK)
            WHERE TenantId=@TenantId AND ProfileId=@ProfileId AND RecordId=@RecordId AND IsDeleted=0;
            """,new{TenantId=tenantId,ProfileId=profileId,RecordId=recordId},transaction,cancellationToken:token));
        if(version is null)throw new KeyNotFoundException("Record not found in this matter.");
        if(expected is null || !version.SequenceEqual(expected))throw new RealPropertyConflictException("Record changed. Refresh and review the current data before saving or removing it.");
    }

    private static Task<string?> SnapshotAsync(IDbConnection connection,IDbTransaction transaction,Guid tenantId,Guid profileId,Guid? recordId,CancellationToken token) => connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
        SELECT (SELECT p.ProfileId,p.MatterId,p.Summary,p.DecisionContractCode,
        JSON_QUERY((SELECT r.RecordId,r.SectionCode,r.Title,r.SourceReference,r.SourceVersionId,r.SourcePassageId,r.IsDeleted,
        JSON_QUERY((SELECT v.ValueId,v.FieldCode,v.TextValue,v.DateValue,v.NumberValue,v.IsDeleted FROM POLOXI.Legal_RPValue v
          WHERE v.TenantId=r.TenantId AND v.RecordId=r.RecordId AND v.IsDeleted=r.IsDeleted FOR JSON PATH)) AS [Values]
        FROM POLOXI.Legal_RPRecord r WHERE r.TenantId=p.TenantId AND r.ProfileId=p.ProfileId AND (@RecordId IS NULL OR r.RecordId=@RecordId) FOR JSON PATH)) AS Records
        FOR JSON PATH,WITHOUT_ARRAY_WRAPPER) FROM POLOXI.Legal_RPProfile p WHERE p.TenantId=@TenantId AND p.ProfileId=@ProfileId;
        """,new{TenantId=tenantId,ProfileId=profileId,RecordId=recordId},transaction,cancellationToken:token));

    private static async Task WriteChangeAsync(IDbConnection connection,IDbTransaction transaction,Guid tenantId,Guid userId,Guid profileId,Guid? recordId,string kind,string? before,CancellationToken token)
    {
        var after=await SnapshotAsync(connection,transaction,tenantId,profileId,recordId,token);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT POLOXI.Legal_RPChange(ProfileId,RecordId,ChangeKind,BeforeJson,AfterJson,TenantId,CreatedByUserId)
            VALUES(@ProfileId,@RecordId,@Kind,@Before,@After,@TenantId,@UserId);
            """,new{ProfileId=profileId,RecordId=recordId,Kind=kind,Before=before,After=after,TenantId=tenantId,UserId=userId},transaction,cancellationToken:token));
    }
}
