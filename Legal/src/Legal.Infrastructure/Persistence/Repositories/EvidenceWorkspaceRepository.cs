using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Text.Json;
using Dapper;
using Legal.Application.Abstractions.Persistence;
using Legal.Application.Features.Intelligence.Decision;

namespace Legal.Infrastructure.Persistence.Repositories;

public sealed class EvidenceWorkspaceRepository(ISqlConnectionFactory connectionFactory, ILegalDocumentCorpusRepository corpus) : IEvidenceWorkspaceRepository
{
    public async Task<EvidenceWorkspaceDto> GetAsync(Guid tenantId, Guid actorUserId, Guid matterId, bool canReadRestricted, CancellationToken token = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(token);
        await RequireMatterAsync(connection, null, tenantId, matterId, token);
        using var multi = await connection.QueryMultipleAsync(new CommandDefinition("""
            SELECT CategoryCode,Code,Name,Description,Icon,SortOrder,IsDefault FROM POLOXI.Legal_EvidenceWorkspaceOption WHERE IsDeleted=0 AND (TenantId IS NULL OR TenantId=@TenantId) ORDER BY CategoryCode,SortOrder;
            SELECT u.Id UserId, COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(u.FirstName,N' ',u.LastName))),N''),u.Email) Name
            FROM SaaS.SaaS_TenantMembership m JOIN dbo.AspNetUsers u ON u.Id=m.UserId
            WHERE m.TenantId=@TenantId AND m.IsDeleted=0 AND m.StatusCode=N'Active' ORDER BY Name;
            SELECT * FROM POLOXI.Legal_EvidenceDocumentReview WHERE TenantId=@TenantId AND DecisionMatterId=@MatterId AND IsDeleted=0;
            SELECT r.*,v.LegalDocumentId,v.VersionNumber,d.FileName,p.PageNumber,p.SectionPath,p.ExtractionConfidence,p.ExtractionMethodCode
            FROM POLOXI.Legal_EvidencePassageReview r
            JOIN POLOXI.Legal_MatterDocumentVersion v ON v.LegalDocumentVersionId=r.LegalDocumentVersionId AND v.TenantId=r.TenantId AND v.IsDeleted=0
            JOIN POLOXI.Legal_MatterDocument d ON d.LegalDocumentId=v.LegalDocumentId AND d.TenantId=r.TenantId AND d.IsDeleted=0
            JOIN POLOXI.Legal_DocumentPassage p ON p.LegalDocumentPassageId=r.LegalDocumentPassageId AND p.TenantId=r.TenantId AND p.IsDeleted=0
            WHERE r.TenantId=@TenantId AND r.DecisionMatterId=@MatterId AND r.IsDeleted=0 ORDER BY r.ReviewedDateUtc DESC;
            SELECT EventId,PassageReviewId,Title,EventDateUtc,DocumentDateUtc,IsDateDisputed,Accounts FROM POLOXI.Legal_EvidenceChronologyEvent WHERE TenantId=@TenantId AND DecisionMatterId=@MatterId AND IsDeleted=0 ORDER BY EventDateUtc;
            SELECT t.DecisionReviewTaskId,s.PassageReviewId,s.LegalFactPropositionId,t.Title,t.Detail,t.RequiredAction,t.AssignedToUserId,t.DueDateUtc,t.StatusCode,t.PriorityCode
            FROM POLOXI.Legal_DecisionReviewTask t JOIN POLOXI.Legal_EvidenceTaskSource s ON s.DecisionReviewTaskId=t.DecisionReviewTaskId AND s.TenantId=t.TenantId AND s.IsDeleted=0
            WHERE t.TenantId=@TenantId AND t.DecisionMatterId=@MatterId AND t.IsDeleted=0 ORDER BY t.DueDateUtc,t.CreatedDateUtc;
            SELECT SavedViewId,Name,ViewCode,SearchTerm,FilterCode,SelectedDocumentId FROM POLOXI.Legal_EvidenceSavedView WHERE TenantId=@TenantId AND DecisionMatterId=@MatterId AND OwnerUserId=@ActorUserId AND IsDeleted=0 ORDER BY Name;
            SELECT PacketId,Title,PacketTypeCode,SubjectName FROM POLOXI.Legal_EvidencePacket WHERE TenantId=@TenantId AND DecisionMatterId=@MatterId AND IsDeleted=0 ORDER BY CreatedDateUtc DESC;
            SELECT i.PacketItemId,i.PacketId,i.PassageReviewId,i.ExhibitLabel,i.SortOrder,i.Notes FROM POLOXI.Legal_EvidencePacketItem i JOIN POLOXI.Legal_EvidencePacket p ON p.PacketId=i.PacketId AND p.TenantId=i.TenantId WHERE i.TenantId=@TenantId AND p.DecisionMatterId=@MatterId AND i.IsDeleted=0 AND p.IsDeleted=0 ORDER BY i.SortOrder;
            SELECT AuditId,EntityId,ActionCode,DetailJson,CreatedByUserId,CreatedDateUtc FROM POLOXI.Legal_EvidenceReviewAudit WHERE TenantId=@TenantId AND DecisionMatterId=@MatterId AND IsDeleted=0 ORDER BY CreatedDateUtc DESC;
            """, new { TenantId = tenantId, ActorUserId = actorUserId, MatterId = matterId }, cancellationToken: token));
        var options = (await multi.ReadAsync<EvidenceWorkspaceOption>()).ToArray();
        var members = (await multi.ReadAsync<EvidenceWorkspaceMember>()).ToArray();
        var documentRows = (await multi.ReadAsync<DocumentReviewRow>()).ToArray();
        var passageRows = (await multi.ReadAsync<PassageReviewRow>()).ToArray();
        var events = (await multi.ReadAsync<EvidenceChronologyDto>()).ToArray();
        var tasks = (await multi.ReadAsync<EvidenceTaskDto>()).ToArray();
        var views = (await multi.ReadAsync<EvidenceSavedViewDto>()).ToArray();
        var packets = (await multi.ReadAsync<PacketRow>()).ToArray();
        var items = (await multi.ReadAsync<PacketItemRow>()).ToArray();
        var audits = (await multi.ReadAsync<EvidenceReviewAuditDto>()).ToArray();
        var blocked = documentRows.Where(r => !EvidenceWorkspacePolicy.CanRead(r, actorUserId, r.CreatedByUserId, canReadRestricted)).Select(r => r.LegalDocumentId).ToHashSet();
        var documents = (await corpus.GetMatterDocumentsAsync(tenantId, matterId, token)).Where(d => !blocked.Contains(d.LegalDocumentId)).ToArray();
        var docIds = documents.Select(d => d.LegalDocumentId).ToHashSet();
        var versionIds = documents.SelectMany(d => d.Versions).Select(v => v.LegalDocumentVersionId).ToHashSet();
        var graph = await corpus.GetMatterEvidenceGraphAsync(tenantId, matterId, token);
        var evidence = graph.Evidence.Where(e => docIds.Contains(e.LegalDocumentId)).ToArray();
        var evidenceIds = evidence.Select(e => e.LegalEvidenceItemId).ToHashSet();
        var propositions = graph.Propositions.Where(p => p.Support.Count == 0 || p.Support.Any(s => evidenceIds.Contains(s.LegalEvidenceItemId)))
            .Select(p => p with { Support = p.Support.Where(s => evidenceIds.Contains(s.LegalEvidenceItemId)).ToArray() }).ToArray();
        var propositionIds = propositions.Select(p => p.LegalFactPropositionId).ToHashSet();
        var allowedPassages = passageRows.Where(r => docIds.Contains(r.LegalDocumentId)).ToArray();
        var reviewIds = allowedPassages.Select(r => r.PassageReviewId!.Value).ToHashSet();
        var allowedPackets = packets.Where(p => items.Where(i => i.PacketId == p.PacketId).All(i => reviewIds.Contains(i.PassageReviewId))).ToArray();
        var visibleEntities = docIds.Concat(reviewIds).Concat(allowedPackets.Select(p => p.PacketId)).ToHashSet();
        var occurrences = (await corpus.GetEvidenceOccurrencesAsync(tenantId, matterId, token)).Where(o => docIds.Contains(o.LegalDocumentId)).ToArray();
        return new(matterId, options, members, documents, occurrences,
            graph with { DocumentCount = documents.Length, Evidence = evidence, Propositions = propositions, SourceAssertions = graph.SourceAssertions.Where(s => versionIds.Contains(s.LegalDocumentVersionId)).ToArray() },
            documentRows.Where(r => docIds.Contains(r.LegalDocumentId)).Select(r => r.ToDto()).ToArray(),
            allowedPassages.Select(r => r.ToDto()).ToArray(), events.Where(e => reviewIds.Contains(e.PassageReviewId)).ToArray(),
            tasks.Where(t => t.PassageReviewId is { } id ? reviewIds.Contains(id) : t.LegalFactPropositionId is { } p && propositionIds.Contains(p)).ToArray(),
            views.Where(v => v.SelectedDocumentId is null || docIds.Contains(v.SelectedDocumentId.Value)).ToArray(),
            allowedPackets.Select(p => new EvidencePacketDto(p.PacketId, p.Title, p.PacketTypeCode, p.SubjectName,
                items.Where(i => i.PacketId == p.PacketId).Select(i => new EvidencePacketItemDto(i.PacketItemId, i.PassageReviewId, i.ExhibitLabel, i.SortOrder, i.Notes)).ToArray())).ToArray(),
            audits.Where(a => visibleEntities.Contains(a.EntityId)).ToArray());
    }

    public async Task<EvidenceSearchResult> SearchAsync(Guid tenantId, Guid actorUserId, Guid matterId, EvidenceSearchRequest request, bool canReadRestricted, CancellationToken token = default)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        var allowed = await GetReadableDocumentIdsAsync(tenantId, actorUserId, matterId, canReadRestricted, token);
        var scope = request.DocumentIds is null ? allowed.ToArray() : request.DocumentIds.Distinct().ToArray();
        if (scope.Any(id => !allowed.Contains(id))) throw new UnauthorizedAccessException("The search scope contains an unavailable source.");
        using var connection = await connectionFactory.CreateOpenConnectionAsync(token);
        await RequireMatterAsync(connection, null, tenantId, matterId, token);
        using var multi = await connection.QueryMultipleAsync(new CommandDefinition("""
            SELECT d.LegalDocumentId,v.LegalDocumentVersionId,p.LegalDocumentPassageId,d.FileName,p.PageNumber,p.SectionPath,p.PassageText,
                CASE WHEN EXISTS(SELECT 1 FROM STRING_SPLIT(@Search,N' ') x WHERE LEN(x.value)>1 AND CHARINDEX(x.value,p.PassageText)>0) THEN N'Source text'
                     WHEN EXISTS(SELECT 1 FROM POLOXI.Legal_EvidencePassageReview r CROSS APPLY STRING_SPLIT(@Search,N' ') x WHERE r.LegalDocumentPassageId=p.LegalDocumentPassageId AND r.TenantId=@Tenant AND r.IsDeleted=0 AND LEN(x.value)>1 AND CHARINDEX(x.value,CONCAT(r.Assessment,N' ',r.ProofGap,N' ',r.AttributedTo))>0) THEN N'Attorney note' ELSE N'Source metadata' END MatchKind
            INTO #Hits FROM POLOXI.Legal_DocumentPassage p
            JOIN POLOXI.Legal_MatterDocumentVersion v ON v.LegalDocumentVersionId=p.LegalDocumentVersionId AND v.TenantId=p.TenantId AND v.IsDeleted=0
            JOIN POLOXI.Legal_MatterDocument d ON d.LegalDocumentId=v.LegalDocumentId AND d.TenantId=v.TenantId AND d.IsDeleted=0
            JOIN OPENJSON(@Scope) ids ON CONVERT(uniqueidentifier,ids.value)=d.LegalDocumentId
            LEFT JOIN POLOXI.Legal_EvidenceDocumentReview dr ON dr.LegalDocumentId=d.LegalDocumentId AND dr.TenantId=d.TenantId AND dr.IsDeleted=0
            WHERE p.TenantId=@Tenant AND d.DecisionMatterId=@Matter AND p.IsDeleted=0
            AND EXISTS(SELECT 1 FROM STRING_SPLIT(@Search,N' ') x WHERE LEN(x.value)>1 AND (
                CHARINDEX(x.value,CONCAT(p.PassageText,N' ',d.FileName,N' ',dr.Title,N' ',dr.Summary,N' ',dr.SourceName))>0
                OR EXISTS(SELECT 1 FROM POLOXI.Legal_EvidenceOccurrence o WHERE o.LegalDocumentVersionId=v.LegalDocumentVersionId AND o.TenantId=@Tenant AND o.IsDeleted=0 AND CHARINDEX(x.value,CONCAT(o.Custodian,N' ',o.BatesStart,N' ',o.BatesEnd,N' ',o.ProductionId))>0)
                OR EXISTS(SELECT 1 FROM POLOXI.Legal_EvidencePassageReview r WHERE r.LegalDocumentPassageId=p.LegalDocumentPassageId AND r.TenantId=@Tenant AND r.IsDeleted=0 AND CHARINDEX(x.value,CONCAT(r.Assessment,N' ',r.ProofGap,N' ',r.AttributedTo))>0)));
            SELECT COUNT(*) FROM #Hits;
            SELECT * FROM #Hits ORDER BY FileName,PageNumber,LegalDocumentPassageId OFFSET @Offset ROWS FETCH NEXT @Size ROWS ONLY;
            DROP TABLE #Hits;
            """, new { Tenant = tenantId, Matter = matterId, Search = request.SearchTerm, Scope = JsonSerializer.Serialize(scope), Offset = ((long)request.PageNumber - 1) * request.PageSize, Size = request.PageSize }, cancellationToken: token));
        var count = await multi.ReadSingleAsync<int>();
        return new(count, request.PageNumber, request.PageSize, scope.Length, (await multi.ReadAsync<EvidenceSearchHit>()).ToArray());
    }

    public async Task<IReadOnlySet<Guid>> GetReadableDocumentIdsAsync(Guid tenantId, Guid actorUserId, Guid matterId, bool canReadRestricted, CancellationToken token = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(token);
        var ids = await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT d.LegalDocumentId FROM POLOXI.Legal_MatterDocument d
            LEFT JOIN POLOXI.Legal_EvidenceDocumentReview r ON r.LegalDocumentId=d.LegalDocumentId AND r.TenantId=d.TenantId AND r.IsDeleted=0
            WHERE d.TenantId=@Tenant AND d.DecisionMatterId=@Matter AND d.IsDeleted=0
              AND (r.IsRestricted IS NULL OR r.IsRestricted=0 OR @Privileged=1 OR r.CreatedByUserId=@Actor OR r.AssignedToUserId=@Actor);
            """, new { Tenant = tenantId, Matter = matterId, Actor = actorUserId, Privileged = canReadRestricted }, cancellationToken: token));
        return ids.ToHashSet();
    }

    public async Task<bool> CanReadVersionAsync(Guid tenantId, Guid actorUserId, Guid versionId, bool canReadRestricted, CancellationToken token = default)
    {
        using var connection = await connectionFactory.CreateOpenConnectionAsync(token);
        return await CanReadVersionAsync(connection, null, tenantId, actorUserId, versionId, canReadRestricted, token);
    }
    private static async Task<bool> CanReadVersionAsync(IDbConnection connection, IDbTransaction? transaction, Guid tenant, Guid actor, Guid version, bool privileged, CancellationToken token)
        => await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM POLOXI.Legal_MatterDocumentVersion v JOIN POLOXI.Legal_MatterDocument d ON d.LegalDocumentId=v.LegalDocumentId AND d.TenantId=v.TenantId
            LEFT JOIN POLOXI.Legal_EvidenceDocumentReview r ON r.LegalDocumentId=d.LegalDocumentId AND r.TenantId=d.TenantId AND r.IsDeleted=0
            WHERE v.LegalDocumentVersionId=@Version AND v.TenantId=@Tenant AND v.IsDeleted=0 AND d.IsDeleted=0
              AND (r.IsRestricted IS NULL OR r.IsRestricted=0 OR @Privileged=1 OR r.CreatedByUserId=@Actor OR r.AssignedToUserId=@Actor);
            """, new { Tenant = tenant, Actor = actor, Version = version, Privileged = privileged }, transaction, cancellationToken: token)) > 0;

    public Task SaveDocumentAsync(Guid tenantId, Guid actorUserId, Guid matterId, Guid documentId, EvidenceDocumentReviewRequest request, bool canReadRestricted, CancellationToken token = default)
        => WriteAsync(tenantId, actorUserId, matterId, documentId, "DOCUMENT_REVIEW", request, async (c, t) =>
        {
            var version = await c.ExecuteScalarAsync<Guid?>(new CommandDefinition("SELECT TOP(1) LegalDocumentVersionId FROM POLOXI.Legal_MatterDocumentVersion WHERE LegalDocumentId=@Document AND TenantId=@Tenant AND IsDeleted=0 ORDER BY VersionNumber DESC;", new { Document = documentId, Tenant = tenantId }, t, cancellationToken: token));
            if (version is null || !await CanReadVersionAsync(c, t, tenantId, actorUserId, version.Value, canReadRestricted, token)) throw new UnauthorizedAccessException("Source access denied.");
            await RequireDocumentAsync(c, t, tenantId, matterId, documentId, token);
            await RequireOptionAsync(c, t, "DOCUMENT_REVIEW", request.ReviewCode, token);
            await RequireOptionAsync(c, t, "QUALITY", request.QualityCode, token);
            await RequireMemberAsync(c, t, tenantId, request.AssignedToUserId, token);
            var parameters = new DynamicParameters(request);
            parameters.Add("TenantId", tenantId); parameters.Add("MatterId", matterId); parameters.Add("DocumentId", documentId); parameters.Add("Actor", actorUserId);
            var affected = await c.ExecuteAsync(new CommandDefinition("""
                IF EXISTS(SELECT 1 FROM POLOXI.Legal_EvidenceDocumentReview WITH(UPDLOCK,HOLDLOCK) WHERE LegalDocumentId=@DocumentId)
                    UPDATE POLOXI.Legal_EvidenceDocumentReview SET Title=@Title,Summary=@Summary,SourceName=@SourceName,AuthorName=@AuthorName,SenderName=@SenderName,RecipientName=@RecipientName,
                    DocumentDateUtc=@DocumentDateUtc,ReceivedDateUtc=@ReceivedDateUtc,ReviewCode=@ReviewCode,QualityCode=@QualityCode,AssignedToUserId=@AssignedToUserId,
                    IsConfidential=@IsConfidential,IsPotentialPrivilege=@IsPotentialPrivilege,IsWorkProduct=@IsWorkProduct,NeedsRedaction=@NeedsRedaction,IsRestricted=@IsRestricted,AllowExport=@AllowExport,
                    FoundationNotes=@FoundationNotes,ObjectionNotes=@ObjectionNotes,StipulationNotes=@StipulationNotes,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@Actor
                    WHERE LegalDocumentId=@DocumentId AND TenantId=@TenantId AND DecisionMatterId=@MatterId AND RowVersion=@RowVersion;
                ELSE
                    INSERT POLOXI.Legal_EvidenceDocumentReview(LegalDocumentId,DecisionMatterId,Title,Summary,SourceName,AuthorName,SenderName,RecipientName,DocumentDateUtc,ReceivedDateUtc,ReviewCode,QualityCode,AssignedToUserId,
                    IsConfidential,IsPotentialPrivilege,IsWorkProduct,NeedsRedaction,IsRestricted,AllowExport,FoundationNotes,ObjectionNotes,StipulationNotes,TenantId,CreatedByUserId)
                    VALUES(@DocumentId,@MatterId,@Title,@Summary,@SourceName,@AuthorName,@SenderName,@RecipientName,@DocumentDateUtc,@ReceivedDateUtc,@ReviewCode,@QualityCode,@AssignedToUserId,
                    @IsConfidential,@IsPotentialPrivilege,@IsWorkProduct,@NeedsRedaction,@IsRestricted,@AllowExport,@FoundationNotes,@ObjectionNotes,@StipulationNotes,@TenantId,@Actor);
                """, parameters, t, cancellationToken: token));
            if (affected == 0) throw new InvalidOperationException("The source review changed. Refresh before saving.");
            return documentId;
        }, token);

    public Task<Guid> SavePassageAsync(Guid tenantId, Guid actorUserId, Guid matterId, EvidencePassageReviewRequest request, bool canReadRestricted, CancellationToken token = default)
    {
        var id = request.PassageReviewId ?? Guid.NewGuid();
        return WriteAsync(tenantId, actorUserId, matterId, id, "PASSAGE_REVIEW", request, async (c, t) =>
        {
            await RequireOptionAsync(c, t, "LINK_REVIEW", request.ReviewCode, token);
            await RequireOptionAsync(c, t, "RELATIONSHIP", request.RelationshipCode, token);
            if (!await CanReadVersionAsync(c, t, tenantId, actorUserId, request.LegalDocumentVersionId, canReadRestricted, token)) throw new UnauthorizedAccessException("Source access denied.");
            var source = await c.QuerySingleOrDefaultAsync<SourceRow>(new CommandDefinition("""
                SELECT p.PassageText,p.SourceSpanJson,v.Sha256Hash FROM POLOXI.Legal_DocumentPassage p
                JOIN POLOXI.Legal_MatterDocumentVersion v ON v.LegalDocumentVersionId=p.LegalDocumentVersionId AND v.TenantId=p.TenantId
                JOIN POLOXI.Legal_MatterDocument d ON d.LegalDocumentId=v.LegalDocumentId AND d.TenantId=v.TenantId
                WHERE p.LegalDocumentPassageId=@Passage AND p.LegalDocumentVersionId=@Version AND p.TenantId=@Tenant AND d.DecisionMatterId=@Matter AND p.IsDeleted=0 AND v.IsDeleted=0 AND d.IsDeleted=0;
                """, new { Passage = request.LegalDocumentPassageId, Version = request.LegalDocumentVersionId, Tenant = tenantId, Matter = matterId }, t, cancellationToken: token));
            if (source is null || !EvidenceWorkspacePolicy.IsExactExcerpt(source.PassageText, request.StartOffset, request.EndOffset, request.QuotedText)) throw new ValidationException("The excerpt does not match its immutable source passage.");
            if (request.ReviewCode is "CONFIRMED" or "CORRECTED" && string.IsNullOrWhiteSpace(source.SourceSpanJson)) throw new ValidationException("This passage has no traceable source span. It may be recorded for review, but cannot be confirmed.");
            await RequirePropositionAsync(c, t, tenantId, matterId, request.LegalFactPropositionId, token);
            if (request.LegalEvidenceItemId is { } evidence && await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM POLOXI.Legal_MatterEvidenceItem WHERE LegalEvidenceItemId=@Evidence AND LegalDocumentPassageId=@Passage AND DecisionMatterId=@Matter AND TenantId=@Tenant AND IsDeleted=0;", new { Evidence = evidence, Passage = request.LegalDocumentPassageId, Matter = matterId, Tenant = tenantId }, t, cancellationToken: token)) != 1) throw new ValidationException("Evidence does not belong to this source passage.");
            var p = new DynamicParameters(request); p.Add("Id", id); p.Add("Tenant", tenantId); p.Add("Matter", matterId); p.Add("Actor", actorUserId); p.Add("Hash", source.Sha256Hash);
            var affected = await c.ExecuteAsync(new CommandDefinition("""
                IF @PassageReviewId IS NULL
                    INSERT POLOXI.Legal_EvidencePassageReview(PassageReviewId,DecisionMatterId,LegalDocumentVersionId,LegalDocumentPassageId,LegalFactPropositionId,LegalEvidenceItemId,SourceVersionHash,QuotedText,StartOffset,EndOffset,
                    RelationshipCode,ReviewCode,IssueCode,AttributedTo,RecordedBy,Assessment,ProofGap,NextAction,CorrectedText,IsMaterial,ReviewedByUserId,TenantId,CreatedByUserId)
                    VALUES(@Id,@Matter,@LegalDocumentVersionId,@LegalDocumentPassageId,@LegalFactPropositionId,@LegalEvidenceItemId,@Hash,@QuotedText,@StartOffset,@EndOffset,@RelationshipCode,@ReviewCode,@IssueCode,@AttributedTo,@RecordedBy,@Assessment,@ProofGap,@NextAction,@CorrectedText,@IsMaterial,@Actor,@Tenant,@Actor);
                ELSE
                    UPDATE POLOXI.Legal_EvidencePassageReview SET LegalFactPropositionId=@LegalFactPropositionId,RelationshipCode=@RelationshipCode,ReviewCode=@ReviewCode,IssueCode=@IssueCode,AttributedTo=@AttributedTo,RecordedBy=@RecordedBy,
                    Assessment=@Assessment,ProofGap=@ProofGap,NextAction=@NextAction,CorrectedText=@CorrectedText,IsMaterial=@IsMaterial,ReviewedByUserId=@Actor,ReviewedDateUtc=SYSUTCDATETIME(),ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@Actor
                    WHERE PassageReviewId=@Id AND DecisionMatterId=@Matter AND TenantId=@Tenant AND IsDeleted=0 AND RowVersion=@RowVersion
                      AND LegalDocumentVersionId=@LegalDocumentVersionId AND LegalDocumentPassageId=@LegalDocumentPassageId AND SourceVersionHash=@Hash AND StartOffset=@StartOffset AND EndOffset=@EndOffset AND QuotedText=@QuotedText;
                """, p, t, cancellationToken: token));
            if (affected == 0) throw new InvalidOperationException("Review changed or its source anchor was altered. Refresh before saving.");
            return id;
        }, token);
    }

    public Task<Guid> SaveEventAsync(Guid tenantId, Guid actorUserId, Guid matterId, EvidenceChronologyRequest request, bool canReadRestricted, CancellationToken token = default)
    {
        var id = Guid.NewGuid();
        return WriteAsync(tenantId, actorUserId, matterId, id, "CHRONOLOGY_EVENT", request, async (c, t) =>
        {
            await RequireReviewAsync(c, t, tenantId, actorUserId, matterId, request.PassageReviewId, canReadRestricted, token);
            var p = new DynamicParameters(request); p.Add("Id", id); p.Add("Tenant", tenantId); p.Add("Matter", matterId); p.Add("Actor", actorUserId);
            await c.ExecuteAsync(new CommandDefinition("INSERT POLOXI.Legal_EvidenceChronologyEvent(EventId,DecisionMatterId,PassageReviewId,Title,EventDateUtc,DocumentDateUtc,IsDateDisputed,Accounts,TenantId,CreatedByUserId) VALUES(@Id,@Matter,@PassageReviewId,@Title,@EventDateUtc,@DocumentDateUtc,@IsDateDisputed,@Accounts,@Tenant,@Actor);", p, t, cancellationToken: token));
            return id;
        }, token);
    }

    public Task<Guid> SaveTaskAsync(Guid tenantId, Guid actorUserId, Guid matterId, EvidenceTaskRequest request, bool canReadRestricted, CancellationToken token = default)
    {
        var id = request.DecisionReviewTaskId ?? Guid.NewGuid();
        return WriteAsync(tenantId, actorUserId, matterId, id, "PROOF_GAP_TASK", request, async (c, t) =>
        {
            if (request.PassageReviewId is { } review) await RequireReviewAsync(c, t, tenantId, actorUserId, matterId, review, canReadRestricted, token);
            await RequirePropositionAsync(c, t, tenantId, matterId, request.LegalFactPropositionId, token);
            if (request.PassageReviewId is null && request.LegalFactPropositionId is null) throw new ValidationException("A proof-gap task must reference a real passage review or proposition.");
            await RequireMemberAsync(c, t, tenantId, request.AssignedToUserId, token);
            await RequireOptionAsync(c, t, "TASK_STATUS", request.StatusCode, token);
            await RequireOptionAsync(c, t, "TASK_PRIORITY", request.PriorityCode, token);
            var kind = await c.QuerySingleAsync<string>(new CommandDefinition("SELECT Code FROM POLOXI.Legal_EvidenceWorkspaceOption WHERE CategoryCode=N'TASK_KIND' AND IsDefault=1 AND IsDeleted=0;", transaction: t, cancellationToken: token));
            var p = new DynamicParameters(request); p.Add("Id", id); p.Add("Tenant", tenantId); p.Add("Matter", matterId); p.Add("Actor", actorUserId); p.Add("Kind", kind);
            var affected = await c.ExecuteAsync(new CommandDefinition("""
                IF @DecisionReviewTaskId IS NULL BEGIN
                    INSERT POLOXI.Legal_DecisionReviewTask(DecisionReviewTaskId,DecisionMatterId,TaskKindCode,Title,Detail,RequiredAction,PriorityCode,StatusCode,AssignedToUserId,DueDateUtc,TenantId,CreatedByUserId)
                    VALUES(@Id,@Matter,@Kind,@Title,@Detail,@RequiredAction,@PriorityCode,@StatusCode,@AssignedToUserId,@DueDateUtc,@Tenant,@Actor);
                    INSERT POLOXI.Legal_EvidenceTaskSource(DecisionReviewTaskId,DecisionMatterId,PassageReviewId,LegalFactPropositionId,TenantId,CreatedByUserId) VALUES(@Id,@Matter,@PassageReviewId,@LegalFactPropositionId,@Tenant,@Actor);
                END ELSE
                    UPDATE POLOXI.Legal_DecisionReviewTask SET Title=@Title,Detail=@Detail,RequiredAction=@RequiredAction,PriorityCode=@PriorityCode,StatusCode=@StatusCode,AssignedToUserId=@AssignedToUserId,DueDateUtc=@DueDateUtc,
                    ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@Actor WHERE DecisionReviewTaskId=@Id AND TenantId=@Tenant AND DecisionMatterId=@Matter AND IsDeleted=0
                    AND EXISTS(SELECT 1 FROM POLOXI.Legal_EvidenceTaskSource s WHERE s.DecisionReviewTaskId=@Id AND s.TenantId=@Tenant AND s.DecisionMatterId=@Matter AND s.IsDeleted=0);
                """, p, t, cancellationToken: token));
            if (affected == 0) throw new InvalidOperationException("Task not found in this matter.");
            return id;
        }, token);
    }

    public Task<Guid> SaveViewAsync(Guid tenantId, Guid actorUserId, Guid matterId, EvidenceSavedViewRequest request, CancellationToken token = default)
    {
        var id = Guid.NewGuid();
        return WriteAsync(tenantId, actorUserId, matterId, id, "SAVED_VIEW", request, async (c, t) =>
        {
            await RequireOptionAsync(c, t, "VIEW", request.ViewCode, token);
            if (request.SelectedDocumentId is { } doc) await RequireDocumentAsync(c, t, tenantId, matterId, doc, token);
            var p = new DynamicParameters(request); p.Add("Id", id); p.Add("Tenant", tenantId); p.Add("Matter", matterId); p.Add("Actor", actorUserId);
            await c.ExecuteAsync(new CommandDefinition("INSERT POLOXI.Legal_EvidenceSavedView(SavedViewId,DecisionMatterId,OwnerUserId,Name,ViewCode,SearchTerm,FilterCode,SelectedDocumentId,TenantId,CreatedByUserId) VALUES(@Id,@Matter,@Actor,@Name,@ViewCode,@SearchTerm,@FilterCode,@SelectedDocumentId,@Tenant,@Actor);", p, t, cancellationToken: token));
            return id;
        }, token);
    }

    public Task<Guid> CreatePacketAsync(Guid tenantId, Guid actorUserId, Guid matterId, EvidencePacketRequest request, CancellationToken token = default)
    {
        var id = Guid.NewGuid();
        return WriteAsync(tenantId, actorUserId, matterId, id, "PACKET_CREATED", request, async (c, t) =>
        {
            await RequireOptionAsync(c, t, "PACKET_TYPE", request.PacketTypeCode, token);
            var p = new DynamicParameters(request); p.Add("Id", id); p.Add("Tenant", tenantId); p.Add("Matter", matterId); p.Add("Actor", actorUserId);
            await c.ExecuteAsync(new CommandDefinition("INSERT POLOXI.Legal_EvidencePacket(PacketId,DecisionMatterId,Title,PacketTypeCode,SubjectName,TenantId,CreatedByUserId) VALUES(@Id,@Matter,@Title,@PacketTypeCode,@SubjectName,@Tenant,@Actor);", p, t, cancellationToken: token));
            return id;
        }, token);
    }

    public Task<Guid> AddPacketItemAsync(Guid tenantId, Guid actorUserId, Guid matterId, Guid packetId, EvidencePacketItemRequest request, bool canReadRestricted, CancellationToken token = default)
    {
        var id = Guid.NewGuid();
        return WriteAsync(tenantId, actorUserId, matterId, packetId, "PACKET_EXCERPT_ADDED", request, async (c, t) =>
        {
            await RequireReviewAsync(c, t, tenantId, actorUserId, matterId, request.PassageReviewId, canReadRestricted, token);
            if (await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM POLOXI.Legal_EvidencePacket WHERE PacketId=@Packet AND DecisionMatterId=@Matter AND TenantId=@Tenant AND IsDeleted=0;", new { Packet = packetId, Matter = matterId, Tenant = tenantId }, t, cancellationToken: token)) != 1) throw new ValidationException("Packet not found in this matter.");
            var p = new DynamicParameters(request); p.Add("Id", id); p.Add("Packet", packetId); p.Add("Tenant", tenantId); p.Add("Actor", actorUserId);
            await c.ExecuteAsync(new CommandDefinition("""
                IF EXISTS(SELECT 1 FROM POLOXI.Legal_EvidencePacketItem WITH(UPDLOCK,HOLDLOCK) WHERE PacketId=@Packet AND PassageReviewId=@PassageReviewId)
                    UPDATE POLOXI.Legal_EvidencePacketItem SET ExhibitLabel=@ExhibitLabel,SortOrder=@SortOrder,Notes=@Notes,IsDeleted=0,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@Actor WHERE PacketId=@Packet AND PassageReviewId=@PassageReviewId AND TenantId=@Tenant;
                ELSE INSERT POLOXI.Legal_EvidencePacketItem(PacketItemId,PacketId,PassageReviewId,ExhibitLabel,SortOrder,Notes,TenantId,CreatedByUserId) VALUES(@Id,@Packet,@PassageReviewId,@ExhibitLabel,@SortOrder,@Notes,@Tenant,@Actor);
                """, p, t, cancellationToken: token));
            return id;
        }, token);
    }
    public Task RemovePacketItemAsync(Guid tenantId, Guid actorUserId, Guid matterId, Guid packetId, Guid itemId, CancellationToken token = default)
        => WriteAsync(tenantId, actorUserId, matterId, packetId, "PACKET_EXCERPT_REMOVED", new { itemId }, async (c, t) =>
        {
            var count = await c.ExecuteAsync(new CommandDefinition("""
                UPDATE i SET IsDeleted=1,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@Actor
                FROM POLOXI.Legal_EvidencePacketItem i JOIN POLOXI.Legal_EvidencePacket p ON p.PacketId=i.PacketId AND p.TenantId=i.TenantId
                WHERE i.PacketItemId=@Item AND i.PacketId=@Packet AND i.TenantId=@Tenant AND p.DecisionMatterId=@Matter AND i.IsDeleted=0 AND p.IsDeleted=0;
                """, new { Item = itemId, Packet = packetId, Tenant = tenantId, Matter = matterId, Actor = actorUserId }, t, cancellationToken: token));
            if (count == 0) throw new InvalidOperationException("Packet excerpt not found.");
            return itemId;
        }, token);

    public Task<string> PreviewPacketAsync(Guid tenantId, Guid actorUserId, Guid matterId, Guid packetId, bool canReadRestricted, CancellationToken token = default)
        => RenderPacketAsync(tenantId, actorUserId, matterId, packetId, canReadRestricted, "PACKET_PREVIEWED", token);

    public Task<string> ExportPacketAsync(Guid tenantId, Guid actorUserId, Guid matterId, Guid packetId, bool canReadRestricted, CancellationToken token = default)
        => RenderPacketAsync(tenantId, actorUserId, matterId, packetId, canReadRestricted, "PACKET_EXPORTED", token);

    private async Task<string> RenderPacketAsync(Guid tenantId, Guid actorUserId, Guid matterId, Guid packetId, bool canReadRestricted, string action, CancellationToken token)
    {
        var workspace = await GetAsync(tenantId, actorUserId, matterId, canReadRestricted, token);
        var packet = workspace.Packets.SingleOrDefault(p => p.PacketId == packetId) ?? throw new UnauthorizedAccessException("Packet contains an unavailable or restricted source.");
        if (packet.Items.Count == 0) throw new ValidationException("Add reviewed source excerpts before exporting.");
        var reviews = workspace.PassageReviews.ToDictionary(r => r.PassageReviewId);
        foreach (var item in packet.Items)
        {
            if (!reviews.TryGetValue(item.PassageReviewId, out var review) || review.Review.ReviewCode is not ("CONFIRMED" or "CORRECTED")) throw new ValidationException("Every exported excerpt must have a human-confirmed or corrected link.");
            if (!EvidenceWorkspacePolicy.CanExport(workspace.DocumentReviews.SingleOrDefault(d => d.LegalDocumentId == review.LegalDocumentId)?.Review)) throw new ValidationException("Export stopped: source sharing approval, privilege or redaction restrictions require review.");
        }
        var html = EvidenceWorkspacePolicy.RenderPacket(packet, reviews);
        await WriteAsync(tenantId, actorUserId, matterId, packetId, action, new { packetId, Count = packet.Items.Count }, (_, _) => Task.FromResult(packetId), token);
        return html;
    }

    private async Task<T> WriteAsync<T>(Guid tenant, Guid actor, Guid matter, Guid entity, string action, object request, Func<IDbConnection, IDbTransaction, Task<T>> write, CancellationToken token)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        using var connection = await connectionFactory.CreateOpenConnectionAsync(token);
        using var transaction = connection.BeginTransaction();
        try
        {
            await RequireMatterAsync(connection, transaction, tenant, matter, token);
            var before = await connection.QueryAsync<string>(new CommandDefinition("SELECT DetailJson FROM POLOXI.Legal_EvidenceReviewAudit WHERE TenantId=@Tenant AND DecisionMatterId=@Matter AND EntityId=@Entity ORDER BY CreatedDateUtc;", new { Tenant = tenant, Matter = matter, Entity = entity }, transaction, cancellationToken: token));
            var result = await write(connection, transaction);
            await connection.ExecuteAsync(new CommandDefinition("INSERT POLOXI.Legal_EvidenceReviewAudit(DecisionMatterId,EntityId,ActionCode,DetailJson,TenantId,CreatedByUserId) VALUES(@Matter,@Entity,@Action,@Detail,@Tenant,@Actor);", new { Matter = matter, Entity = entity, Action = action, Detail = JsonSerializer.Serialize(new { PreviousAuditCount = before.Count(), Request = request }), Tenant = tenant, Actor = actor }, transaction, cancellationToken: token));
            transaction.Commit();
            return result;
        }
        catch { transaction.Rollback(); throw; }
    }
    private static async Task RequireMatterAsync(IDbConnection c, IDbTransaction? t, Guid tenant, Guid matter, CancellationToken token)
    {
        if (await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM POLOXI.Legal_DecisionMatter WHERE DecisionMatterId=@Matter AND TenantId=@Tenant AND IsDeleted=0;", new { Tenant = tenant, Matter = matter }, t, cancellationToken: token)) != 1) throw new UnauthorizedAccessException("Matter not found in this tenant.");
    }
    private static async Task RequireDocumentAsync(IDbConnection c, IDbTransaction t, Guid tenant, Guid matter, Guid doc, CancellationToken token)
    {
        if (await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM POLOXI.Legal_MatterDocument WHERE LegalDocumentId=@Doc AND TenantId=@Tenant AND DecisionMatterId=@Matter AND IsDeleted=0;", new { Doc = doc, Tenant = tenant, Matter = matter }, t, cancellationToken: token)) != 1) throw new UnauthorizedAccessException("Source not found in this matter.");
    }
    private static async Task RequireOptionAsync(IDbConnection c, IDbTransaction t, string category, string code, CancellationToken token)
    {
        if (await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM POLOXI.Legal_EvidenceWorkspaceOption WHERE CategoryCode=@Category AND Code=@Code AND IsDeleted=0;", new { Category = category, Code = code }, t, cancellationToken: token)) != 1) throw new ValidationException("The selected value is not an active database configuration value.");
    }
    private static async Task RequireMemberAsync(IDbConnection c, IDbTransaction t, Guid tenant, Guid? member, CancellationToken token)
    {
        if (member is { } user && await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM SaaS.SaaS_TenantMembership WHERE TenantId=@Tenant AND UserId=@User AND IsDeleted=0 AND StatusCode=N'Active';", new { Tenant = tenant, User = user }, t, cancellationToken: token)) == 0) throw new ValidationException("Reviewer must be an active member of this tenant.");
    }
    private static async Task RequirePropositionAsync(IDbConnection c, IDbTransaction t, Guid tenant, Guid matter, Guid? proposition, CancellationToken token)
    {
        if (proposition is { } id && await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM POLOXI.Legal_MatterFactProposition WHERE LegalFactPropositionId=@Id AND TenantId=@Tenant AND DecisionMatterId=@Matter AND IsDeleted=0;", new { Id = id, Tenant = tenant, Matter = matter }, t, cancellationToken: token)) != 1) throw new ValidationException("Proposition not found in this matter.");
    }
    private static async Task RequireReviewAsync(IDbConnection c, IDbTransaction t, Guid tenant, Guid actor, Guid matter, Guid review, bool privileged, CancellationToken token)
    {
        var version = await c.ExecuteScalarAsync<Guid?>(new CommandDefinition("SELECT LegalDocumentVersionId FROM POLOXI.Legal_EvidencePassageReview WHERE PassageReviewId=@Review AND TenantId=@Tenant AND DecisionMatterId=@Matter AND IsDeleted=0;", new { Review = review, Tenant = tenant, Matter = matter }, t, cancellationToken: token));
        if (version is null || !await CanReadVersionAsync(c, t, tenant, actor, version.Value, privileged, token)) throw new UnauthorizedAccessException("Reviewed passage is unavailable in this matter.");
    }

    private sealed record SourceRow(string PassageText, string? SourceSpanJson, string Sha256Hash);
    private sealed record PacketRow(Guid PacketId, string Title, string PacketTypeCode, string? SubjectName);
    private sealed record PacketItemRow(Guid PacketItemId, Guid PacketId, Guid PassageReviewId, string? ExhibitLabel, int SortOrder, string? Notes);
    private sealed record DocumentReviewRow : EvidenceDocumentReviewRequest
    {
        public Guid LegalDocumentId { get; init; }
        public Guid DecisionMatterId { get; init; }
        public Guid TenantId { get; init; }
        public DateTime CreatedDateUtc { get; init; }
        public Guid? CreatedByUserId { get; init; }
        public DateTime? ModifiedDateUtc { get; init; }
        public Guid? ModifiedByUserId { get; init; }
        public EvidenceDocumentReviewDto ToDto() => new() { LegalDocumentId = LegalDocumentId, DecisionMatterId = DecisionMatterId, TenantId = TenantId, CreatedDateUtc = CreatedDateUtc, CreatedByUserId = CreatedByUserId, ModifiedDateUtc = ModifiedDateUtc, ModifiedByUserId = ModifiedByUserId, Review = this };
    }
    private sealed record PassageReviewRow : EvidencePassageReviewRequest
    {
        public Guid DecisionMatterId { get; init; }
        public Guid LegalDocumentId { get; init; }
        public string FileName { get; init; } = string.Empty;
        public int VersionNumber { get; init; }
        public int? PageNumber { get; init; }
        public string? SectionPath { get; init; }
        public decimal? ExtractionConfidence { get; init; }
        public string? ExtractionMethodCode { get; init; }
        public string SourceVersionHash { get; init; } = string.Empty;
        public Guid ReviewedByUserId { get; init; }
        public DateTime ReviewedDateUtc { get; init; }
        public Guid TenantId { get; init; }
        public DateTime CreatedDateUtc { get; init; }
        public Guid? CreatedByUserId { get; init; }
        public DateTime? ModifiedDateUtc { get; init; }
        public Guid? ModifiedByUserId { get; init; }
        public EvidencePassageReviewDto ToDto() => new() { PassageReviewId = PassageReviewId!.Value, DecisionMatterId = DecisionMatterId, LegalDocumentId = LegalDocumentId, FileName = FileName, VersionNumber = VersionNumber, PageNumber = PageNumber, SectionPath = SectionPath, ExtractionConfidence = ExtractionConfidence, ExtractionMethodCode = ExtractionMethodCode, SourceVersionHash = SourceVersionHash, ReviewedByUserId = ReviewedByUserId, ReviewedDateUtc = ReviewedDateUtc, TenantId = TenantId, CreatedDateUtc = CreatedDateUtc, CreatedByUserId = CreatedByUserId, ModifiedDateUtc = ModifiedDateUtc, ModifiedByUserId = ModifiedByUserId, Review = this };
    }
}
