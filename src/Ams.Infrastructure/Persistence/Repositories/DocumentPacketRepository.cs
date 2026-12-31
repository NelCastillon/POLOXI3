using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Documents;
using Dapper;
using System.Text.Json;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class DocumentPacketRepository : IDocumentPacketRepository
{
    private const string PacketSelectColumns = @"
        p.DocumentPacketId, p.TenantId, p.PacketName, p.PacketType, p.PolicyNumber, p.Status,
        p.AiAssisted, p.Description, p.RecipientEmail, p.DeliveryMethod, p.SentDateUtc,
        p.MergedDateUtc, p.CreatedDateUtc";

    private readonly ISqlConnectionFactory _connectionFactory;

    public DocumentPacketRepository(ISqlConnectionFactory connectionFactory) => _connectionFactory = connectionFactory;

    public async Task<IReadOnlyList<DocumentPacketDto>> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = $@"
SELECT {PacketSelectColumns}
FROM DMS.DocumentPacket p
WHERE p.TenantId = @TenantId AND p.IsDeleted = 0
ORDER BY p.CreatedDateUtc DESC, p.DocumentPacketId;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packets = (await cn.QueryAsync<DocumentPacketDto>(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: cancellationToken))).AsList();
        if (packets.Count == 0) return packets;

        var documents = (await GetDocumentsAsync(tenantId, null, cancellationToken)).ToLookup(d => d.DocumentPacketId);
        foreach (var packet in packets)
        {
            SetDocuments(packet, documents[packet.DocumentPacketId].ToList());
        }

        return packets;
    }

    public async Task<DocumentPacketDto?> GetByIdAsync(Guid tenantId, Guid documentPacketId, CancellationToken cancellationToken = default)
    {
        const string sql = $@"
SELECT {PacketSelectColumns}
FROM DMS.DocumentPacket p
WHERE p.TenantId = @TenantId AND p.DocumentPacketId = @DocumentPacketId AND p.IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var packet = await cn.QuerySingleOrDefaultAsync<DocumentPacketDto>(new CommandDefinition(sql, new { TenantId = tenantId, DocumentPacketId = documentPacketId }, cancellationToken: cancellationToken));
        if (packet is null) return null;
        SetDocuments(packet, await GetDocumentsAsync(tenantId, documentPacketId, cancellationToken));
        return packet;
    }

    private static void SetDocuments(DocumentPacketDto packet, IReadOnlyList<DocumentPacketDocumentDto> documents)
    {
        packet.Documents = documents;
        packet.DocumentCount = documents.Count;
        packet.ReadyCount = documents.Count(d => d.DocumentId.HasValue && string.Equals(d.Status, "Ready", StringComparison.OrdinalIgnoreCase));
        packet.MissingCount = documents.Count(d => !d.DocumentId.HasValue || string.Equals(d.Status, "Missing", StringComparison.OrdinalIgnoreCase));
    }

    public async Task<Guid> CreateAsync(CreateDocumentPacketRequest request, CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid();
        const string sql = @"
INSERT INTO DMS.DocumentPacket
    (DocumentPacketId, TenantId, PacketName, PacketType, PolicyNumber, Status, AiAssisted, Description, CreatedDateUtc, CreatedByUserId, IsDeleted)
SELECT @DocumentPacketId, @TenantId, @PacketName, @PacketType, @PolicyNumber, N'Draft', 0, @Description, SYSUTCDATETIME(), @CreatedByUserId, 0
WHERE EXISTS (
    SELECT 1 FROM DMS.DocumentGroup g
    JOIN DMS.DocumentKind k ON k.DocumentKindId=g.DocumentKindId AND k.TenantId=g.TenantId
    JOIN DMS.DocumentCategory c ON c.DocumentCategoryId=g.CategoryId AND c.TenantId=g.TenantId
    WHERE g.TenantId=@TenantId AND k.KindCode=N'PacketTemplate' AND g.GroupCode=@PacketType
      AND g.IsActive=1 AND g.IsDeleted=0 AND k.IsDeleted=0 AND c.IsActive=1 AND c.IsDeleted=0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await cn.ExecuteAsync(new CommandDefinition(sql, new
        {
            DocumentPacketId = id,
            request.TenantId,
            request.PacketName,
            request.PacketType,
            request.PolicyNumber,
            request.Description,
            request.CreatedByUserId
        }, cancellationToken: cancellationToken));
        return affected > 0 ? id : Guid.Empty;
    }

    public async Task<Guid?> AddDocumentAsync(Guid tenantId, AddDocumentPacketDocumentRequest request, CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid();
        const string sql = @"
SET XACT_ABORT ON; BEGIN TRAN;
IF NOT EXISTS (SELECT 1 FROM DMS.DocumentPacket WITH (UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND DocumentPacketId=@DocumentPacketId AND IsDeleted=0 AND Status=N'Draft')
BEGIN ROLLBACK; SELECT CAST(NULL AS UNIQUEIDENTIFIER); RETURN; END;
DECLARE @SortOrder INT = COALESCE((SELECT MAX(SortOrder) + 1 FROM DMS.DocumentPacketDocument WHERE DocumentPacketId = @DocumentPacketId AND IsDeleted = 0), 1);
INSERT INTO DMS.DocumentPacketDocument
    (PacketDocumentId, DocumentPacketId, DocumentId, DocumentName, DocumentType, IsRequired, Status, SortOrder, CreatedDateUtc, CreatedByUserId, IsDeleted)
SELECT @PacketDocumentId, @DocumentPacketId, d.DocumentId, d.FileName, d.DocumentTypeCode, @IsRequired, N'Ready', @SortOrder, SYSUTCDATETIME(), @CreatedByUserId, 0
FROM DMS.Document d WITH (UPDLOCK,HOLDLOCK)
WHERE d.TenantId=@TenantId AND d.DocumentId=@DocumentId AND d.IsDeleted=0 AND (d.StatusCode IS NULL OR d.StatusCode<>N'Archived') AND DATALENGTH(d.FileName)<=520
AND NOT EXISTS (SELECT 1 FROM DMS.DocumentPacketDocument pd WHERE pd.DocumentPacketId=@DocumentPacketId AND pd.DocumentId=@DocumentId AND pd.IsDeleted=0);
IF @@ROWCOUNT=0 BEGIN ROLLBACK; SELECT CAST(NULL AS UNIQUEIDENTIFIER); RETURN; END;
COMMIT; SELECT @PacketDocumentId;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.ExecuteScalarAsync<Guid?>(new CommandDefinition(sql, new
        {
            TenantId = tenantId,
            PacketDocumentId = id,
            request.DocumentPacketId,
            request.DocumentId,
            request.IsRequired,
            request.CreatedByUserId
        }, cancellationToken: cancellationToken));
    }

    public async Task<bool> RemoveDocumentAsync(Guid tenantId, Guid packetDocumentId, Guid? modifiedByUserId, CancellationToken cancellationToken = default)
    {
        const string sql = @"
UPDATE pd
SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ModifiedByUserId
FROM DMS.DocumentPacketDocument pd
JOIN DMS.DocumentPacket p WITH (UPDLOCK,HOLDLOCK) ON p.DocumentPacketId=pd.DocumentPacketId
WHERE p.TenantId=@TenantId AND p.IsDeleted=0 AND p.Status=N'Draft' AND pd.PacketDocumentId=@PacketDocumentId AND pd.IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.ExecuteAsync(new CommandDefinition(sql, new { TenantId = tenantId, PacketDocumentId = packetDocumentId, ModifiedByUserId = modifiedByUserId }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<bool> ReorderDocumentsAsync(Guid tenantId, ReorderDocumentPacketDocumentsRequest request, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SET XACT_ABORT ON; BEGIN TRAN;
IF NOT EXISTS (SELECT 1 FROM DMS.DocumentPacket WITH (UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND DocumentPacketId=@DocumentPacketId AND IsDeleted=0 AND Status=N'Draft')
BEGIN ROLLBACK; SELECT CAST(0 AS BIT); RETURN; END;
DECLARE @Order TABLE (PacketDocumentId UNIQUEIDENTIFIER PRIMARY KEY, SortOrder INT);
INSERT @Order SELECT CONVERT(UNIQUEIDENTIFIER,[value]), CONVERT(INT,[key])+1 FROM OPENJSON(@Ids);
IF (SELECT COUNT(*) FROM @Order) <> (SELECT COUNT(*) FROM DMS.DocumentPacketDocument WHERE DocumentPacketId=@DocumentPacketId AND IsDeleted=0)
BEGIN ROLLBACK; SELECT CAST(0 AS BIT); RETURN; END;
UPDATE pd SET SortOrder=o.SortOrder, ModifiedDateUtc=SYSUTCDATETIME(), ModifiedByUserId=@ModifiedByUserId
FROM DMS.DocumentPacketDocument pd JOIN @Order o ON o.PacketDocumentId=pd.PacketDocumentId
WHERE pd.DocumentPacketId=@DocumentPacketId AND pd.IsDeleted=0;
IF @@ROWCOUNT <> (SELECT COUNT(*) FROM @Order) BEGIN ROLLBACK; SELECT CAST(0 AS BIT); RETURN; END;
COMMIT; SELECT CAST(1 AS BIT);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.ExecuteScalarAsync<bool>(new CommandDefinition(sql, new { TenantId = tenantId, request.DocumentPacketId, Ids = JsonSerializer.Serialize(request.PacketDocumentIds), request.ModifiedByUserId }, cancellationToken: cancellationToken));
    }

    public async Task<bool> DeleteAsync(Guid tenantId, Guid documentPacketId, Guid? modifiedByUserId, CancellationToken cancellationToken = default)
    {
        const string sql = @"
SET XACT_ABORT ON; BEGIN TRAN;
UPDATE DMS.DocumentPacket
SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ModifiedByUserId
WHERE TenantId=@TenantId AND DocumentPacketId=@DocumentPacketId AND IsDeleted=0 AND Status=N'Draft';
IF @@ROWCOUNT=0 BEGIN ROLLBACK; SELECT CAST(0 AS BIT); RETURN; END;
UPDATE DMS.DocumentPacketDocument
SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME(), ModifiedByUserId = @ModifiedByUserId
WHERE DocumentPacketId = @DocumentPacketId AND IsDeleted = 0;
COMMIT; SELECT CAST(1 AS BIT);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await cn.ExecuteScalarAsync<bool>(new CommandDefinition(sql, new { TenantId = tenantId, DocumentPacketId = documentPacketId, ModifiedByUserId = modifiedByUserId }, cancellationToken: cancellationToken));
    }

    private async Task<IReadOnlyList<DocumentPacketDocumentDto>> GetDocumentsAsync(Guid tenantId, Guid? documentPacketId, CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT pd.PacketDocumentId, pd.DocumentPacketId, d.DocumentId, pd.DocumentName, pd.DocumentType, pd.IsRequired, pd.Status, pd.SortOrder, pd.CreatedDateUtc
FROM DMS.DocumentPacketDocument pd
JOIN DMS.DocumentPacket p ON p.DocumentPacketId=pd.DocumentPacketId AND p.TenantId=@TenantId AND p.IsDeleted=0
LEFT JOIN DMS.Document d ON d.DocumentId=pd.DocumentId AND d.TenantId=p.TenantId AND d.IsDeleted=0 AND (d.StatusCode IS NULL OR d.StatusCode<>N'Archived')
WHERE (@DocumentPacketId IS NULL OR pd.DocumentPacketId=@DocumentPacketId) AND pd.IsDeleted=0
ORDER BY pd.DocumentPacketId, pd.SortOrder, pd.PacketDocumentId;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var result = await cn.QueryAsync<DocumentPacketDocumentDto>(new CommandDefinition(sql, new { TenantId = tenantId, DocumentPacketId = documentPacketId }, cancellationToken: cancellationToken));
        return result.AsList();
    }
}
