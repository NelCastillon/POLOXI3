using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Legal.Application.Abstractions.Persistence;
using Legal.Application.Features.Intelligence.Decision;

namespace Legal.Infrastructure.Persistence.Repositories;

public sealed class LegalSampleCorpusRepository(ISqlConnectionFactory connectionFactory) : ILegalSampleCorpusRepository
{
    public async Task<SampleCorpusReport> InsertFixturesAsync(Guid tenantId, Guid actorId, Guid matterId, string packCode, IReadOnlyList<LegalSampleDocument> documents, CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty || actorId == Guid.Empty || documents.Count == 0)
            throw new ArgumentException("Tenant, actor and fixture documents are required.");
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        try
        {
            var valid = await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
                SELECT COUNT(*) FROM POLOXI.Legal_DecisionMatter WITH (UPDLOCK,HOLDLOCK)
                WHERE TenantId=@TenantId AND DecisionMatterId=@MatterId AND IsDeleted=0;
                """, new { TenantId = tenantId, MatterId = matterId }, transaction, cancellationToken: cancellationToken));
            if (valid != 1) throw new KeyNotFoundException("Matter not found in the authenticated tenant.");
            var existing = (await connection.QueryAsync<Guid>(new CommandDefinition("""
                SELECT LegalDocumentId FROM POLOXI.Legal_MatterDocument WITH (UPDLOCK,HOLDLOCK)
                WHERE TenantId=@TenantId AND DecisionMatterId=@MatterId AND IsDeleted=0;
                """, new { TenantId = tenantId, MatterId = matterId }, transaction, cancellationToken: cancellationToken))).ToArray();
            if (existing.Length != 0)
            {
                transaction.Commit();
                return new("UNCHANGED", 0, existing, []);
            }
            var packId = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
                SELECT TOP (1) p.DecisionDomainPackId FROM POLOXI.Legal_DecisionDomainPack p
                WHERE p.PackCode=@PackCode AND p.IsDeleted=0 AND (p.TenantId IS NULL OR p.TenantId=@TenantId)
                  AND EXISTS (SELECT 1 FROM POLOXI.Legal_DecisionDomainPackDocumentType d
                    WHERE d.DecisionDomainPackId=p.DecisionDomainPackId AND d.DocumentTypeCode=N'SYNTHETIC_CASE_ACCOUNT'
                      AND d.IsDeleted=0 AND d.IsActive=1 AND (d.TenantId IS NULL OR d.TenantId=@TenantId))
                ORDER BY CASE WHEN p.TenantId=@TenantId THEN 0 ELSE 1 END,p.DecisionDomainPackId;
                """, new { TenantId = tenantId, PackCode = packCode }, transaction, cancellationToken: cancellationToken));
            if (packId is null) throw new InvalidOperationException("Synthetic document configuration is missing; apply migration 0506 first.");
            var ids = new List<Guid>();
            foreach (var document in documents)
            {
                var documentId = Guid.NewGuid();
                var versionId = Guid.NewGuid();
                var text = document.Text.Replace("\r\n", "\n");
                var bytes = Encoding.UTF8.GetBytes(text);
                var hash = Convert.ToHexString(SHA256.HashData(bytes));
                await connection.ExecuteAsync(new CommandDefinition("""
                    INSERT POLOXI.Legal_MatterDocument
                        (LegalDocumentId,DecisionMatterId,DecisionDomainPackId,DocumentControlNumber,FileName,ContentType,DocumentTypeCode,StatusCode,CurrentVersionNumber,TenantId,CreatedByUserId)
                    VALUES (@DocumentId,@MatterId,@PackId,@Control,@FileName,N'text/plain',N'SYNTHETIC_CASE_ACCOUNT',N'SYNTHETIC_FIXTURE',1,@TenantId,@ActorId);
                    INSERT POLOXI.Legal_MatterDocumentVersion
                        (LegalDocumentVersionId,LegalDocumentId,VersionNumber,Sha256Hash,StorageReference,FileSizeBytes,MalwareStatusCode,ProcessingStatusCode,NativeTextAvailable,TenantId,CreatedByUserId)
                    VALUES (@VersionId,@DocumentId,1,@Hash,@Reference,@Size,N'NOT_SCANNED',N'SYNTHETIC_FIXTURE',0,@TenantId,@ActorId);
                    """, new
                    {
                        DocumentId = documentId, VersionId = versionId, MatterId = matterId, PackId = packId,
                        Control = $"SYNTHETIC-{documentId:N}", FileName = $"SYNTHETIC-TEST-{document.Key}.txt",
                        TenantId = tenantId, ActorId = actorId, Hash = hash, Size = bytes.LongLength,
                        Reference = $"fixture://synthetic-ui-repository/{tenantId:N}/{matterId:N}/{documentId:N}"
                    }, transaction, cancellationToken: cancellationToken));
                var offset = 0;
                var sequence = 0;
                foreach (var paragraph in text.Split("\n\n", StringSplitOptions.None))
                {
                    var start = offset;
                    offset += paragraph.Length + 2;
                    if (string.IsNullOrWhiteSpace(paragraph)) continue;
                    sequence++;
                    await connection.ExecuteAsync(new CommandDefinition("""
                        INSERT POLOXI.Legal_DocumentPassage
                            (LegalDocumentPassageId,LegalDocumentVersionId,SectionPath,SequenceNumber,PassageText,ExtractionMethodCode,SourceSpanJson,EpistemicStateCode,ContentHash,TenantId,CreatedByUserId)
                        VALUES (@PassageId,@VersionId,N'SYNTHETIC TEST — supplied profile',@Sequence,@Text,N'MANUAL_ENTRY',@Span,N'PROPOSED',@Hash,@TenantId,@ActorId);
                        INSERT POLOXI.Legal_MatterEvidenceItem
                            (LegalEvidenceItemId,DecisionMatterId,LegalDocumentVersionId,LegalDocumentPassageId,EvidenceTypeCode,DimensionCode,Summary,EvidenceStateCode,GenerationOriginCode,TenantId,CreatedByUserId)
                        VALUES (@EvidenceId,@MatterId,@VersionId,@PassageId,N'SOURCE_DOCUMENT',N'DOCUMENT_INTAKE',@Summary,N'PROPOSED',N'SYNTHETIC_FIXTURE',@TenantId,@ActorId);
                        INSERT POLOXI.Legal_MatterFactProposition
                            (LegalFactPropositionId,DecisionMatterId,PropositionText,FactStateCode,GenerationOriginCode,IsDecisionAuthoritative,TenantId,CreatedByUserId)
                        VALUES (@FactId,@MatterId,@Summary,N'ALLEGED',N'SYNTHETIC_FIXTURE',0,@TenantId,@ActorId);
                        INSERT POLOXI.Legal_MatterPropositionSupport
                            (LegalPropositionSupportId,LegalFactPropositionId,LegalEvidenceItemId,RelationshipTypeCode,AssessmentReason,TenantId,CreatedByUserId)
                        VALUES (NEWID(),@FactId,@EvidenceId,N'RELATED_TO',N'Synthetic UI/repository fixture association only; no verified support or authentic original.',@TenantId,@ActorId);
                        """, new
                        {
                            PassageId = Guid.NewGuid(), EvidenceId = Guid.NewGuid(), FactId = Guid.NewGuid(), VersionId = versionId,
                            MatterId = matterId, Sequence = sequence, Text = paragraph,
                            Summary = "SYNTHETIC TEST ONLY: " + paragraph[..Math.Min(paragraph.Length, 1979)],
                            Span = JsonSerializer.Serialize(new { Offset = start, Length = paragraph.Length }),
                            Hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(paragraph))), TenantId = tenantId, ActorId = actorId
                        }, transaction, cancellationToken: cancellationToken));
                }
                ids.Add(documentId);
            }
            transaction.Commit();
            return new("SYNTHETIC_FIXTURE", ids.Count, ids, []);
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public async Task<bool> IsDocumentTypeConfiguredAsync(Guid tenantId, string packCode, string documentTypeCode, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM POLOXI.Legal_DecisionDomainPackDocumentType d
            JOIN POLOXI.Legal_DecisionDomainPack p ON p.DecisionDomainPackId=d.DecisionDomainPackId
            WHERE p.PackCode=@PackCode AND p.IsDeleted=0 AND d.IsDeleted=0 AND d.IsActive=1
              AND d.DocumentTypeCode=@DocumentTypeCode
              AND (p.TenantId IS NULL OR p.TenantId=@TenantId) AND (d.TenantId IS NULL OR d.TenantId=@TenantId);
            """, new { TenantId = tenantId, PackCode = packCode, DocumentTypeCode = documentTypeCode }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<IReadOnlyList<LegacySampleDocumentIssue>> InspectLegacyAsync(Guid tenantId, Guid matterId, CancellationToken cancellationToken = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return (await connection.QueryAsync<LegacySampleDocumentIssue>(new CommandDefinition("""
            SELECT d.LegalDocumentId DocumentId,v.LegalDocumentVersionId VersionId,d.FileName,v.StorageReference,
                (SELECT COUNT(*) FROM POLOXI.Legal_DocumentPassage p WHERE p.TenantId=@TenantId
                    AND p.LegalDocumentVersionId=v.LegalDocumentVersionId AND p.IsDeleted=0 AND p.EpistemicStateCode=N'VERIFIED') VerifiedPassages,
                (SELECT COUNT(*) FROM POLOXI.Legal_MatterEvidenceItem e WHERE e.TenantId=@TenantId
                    AND e.LegalDocumentVersionId=v.LegalDocumentVersionId AND e.IsDeleted=0) EvidenceItems,
                (SELECT COUNT(DISTINCT s.LegalFactPropositionId) FROM POLOXI.Legal_MatterPropositionSupport s
                    JOIN POLOXI.Legal_MatterEvidenceItem e ON e.LegalEvidenceItemId=s.LegalEvidenceItemId AND e.TenantId=@TenantId AND e.IsDeleted=0
                    WHERE s.TenantId=@TenantId AND s.IsDeleted=0 AND e.LegalDocumentVersionId=v.LegalDocumentVersionId) SupportedPropositions,
                (SELECT COUNT(*) FROM POLOXI.Legal_DecisionSession s WHERE s.TenantId=@TenantId AND s.MatterId=@MatterId AND s.IsDeleted=0) MatterSessions
            FROM POLOXI.Legal_MatterDocument d
            JOIN POLOXI.Legal_MatterDocumentVersion v ON v.LegalDocumentId=d.LegalDocumentId AND v.TenantId=@TenantId AND v.IsDeleted=0
            WHERE d.TenantId=@TenantId AND d.DecisionMatterId=@MatterId AND d.IsDeleted=0
              AND v.StorageReference LIKE N'seed://%'
            ORDER BY d.FileName,v.VersionNumber;
            """, new { TenantId = tenantId, MatterId = matterId }, cancellationToken: cancellationToken))).ToArray();
    }
}
