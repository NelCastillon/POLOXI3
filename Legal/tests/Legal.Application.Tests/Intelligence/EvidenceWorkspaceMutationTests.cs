using System.Data;
using System.Reflection;
using Dapper;
using Legal.Application.Abstractions.Persistence;
using Legal.Application.Features.Intelligence.Decision;
using Legal.Application.Features.Intelligence.Decision.Media;
using Legal.Infrastructure.Persistence.Repositories;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class EvidenceWorkspaceMutationTests
{
    [Fact]
    public async Task LocalOnlyMutationsPreserveAnchorsRejectStaleWritesAndAuditAtomically()
    {
        var enabled = Environment.GetEnvironmentVariable("LEGAL_EVIDENCE_MUTATION_LOCAL");
        if (enabled != "1") return;
        var database = "EvidenceWorkspaceTests_" + Guid.NewGuid().ToString("N");
        const string server = "Server=.\\SQLEXPRESS;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;";
        await using var master = new SqlConnection(server + "Database=master");
        await master.OpenAsync();
        await master.ExecuteAsync($"CREATE DATABASE [{database}];");
        try
        {
            var factory = new LocalFactory(server + $"Database={database}");
            using var c = await factory.CreateOpenConnectionAsync();
            await c.ExecuteAsync("CREATE SCHEMA POLOXI;");
            await c.ExecuteAsync("CREATE SCHEMA SaaS;");
            await c.ExecuteAsync("""
                CREATE TABLE POLOXI.Legal_DecisionMatter(DecisionMatterId uniqueidentifier PRIMARY KEY,TenantId uniqueidentifier,IsDeleted bit DEFAULT 0);
                CREATE TABLE POLOXI.Legal_MatterDocument(LegalDocumentId uniqueidentifier PRIMARY KEY,DecisionMatterId uniqueidentifier,TenantId uniqueidentifier,IsDeleted bit DEFAULT 0);
                CREATE TABLE POLOXI.Legal_MatterDocumentVersion(LegalDocumentVersionId uniqueidentifier PRIMARY KEY,LegalDocumentId uniqueidentifier,VersionNumber int,Sha256Hash char(64),TenantId uniqueidentifier,IsDeleted bit DEFAULT 0);
                CREATE TABLE POLOXI.Legal_DocumentPassage(LegalDocumentPassageId uniqueidentifier PRIMARY KEY,LegalDocumentVersionId uniqueidentifier,PassageText nvarchar(max),SourceSpanJson nvarchar(max),TenantId uniqueidentifier,IsDeleted bit DEFAULT 0);
                CREATE TABLE POLOXI.Legal_MatterFactProposition(LegalFactPropositionId uniqueidentifier PRIMARY KEY,DecisionMatterId uniqueidentifier,TenantId uniqueidentifier,IsDeleted bit DEFAULT 0);
                CREATE TABLE POLOXI.Legal_MatterEvidenceItem(LegalEvidenceItemId uniqueidentifier PRIMARY KEY,LegalDocumentPassageId uniqueidentifier,DecisionMatterId uniqueidentifier,TenantId uniqueidentifier,IsDeleted bit DEFAULT 0);
                CREATE TABLE SaaS.SaaS_TenantMembership(UserId uniqueidentifier,TenantId uniqueidentifier,StatusCode nvarchar(60),IsDeleted bit DEFAULT 0);
                CREATE TABLE POLOXI.Legal_DecisionReviewTask(DecisionReviewTaskId uniqueidentifier PRIMARY KEY,DecisionMatterId uniqueidentifier,TaskKindCode nvarchar(60),Title nvarchar(400),Detail nvarchar(4000),RequiredAction nvarchar(4000),PriorityCode nvarchar(60),StatusCode nvarchar(60),AssignedToUserId uniqueidentifier,TenantId uniqueidentifier,CreatedByUserId uniqueidentifier,CreatedDateUtc datetime2 DEFAULT SYSUTCDATETIME(),ModifiedDateUtc datetime2,ModifiedByUserId uniqueidentifier,IsDeleted bit DEFAULT 0);
                """);
            var migration = typeof(EvidenceWorkspaceRepository).Assembly;
            using var stream = migration.GetManifestResourceStream("Legal.Infrastructure.Migrations.0509_LegalEvidenceReviewWorkspace.sql")!;
            using var reader = new StreamReader(stream);
            await c.ExecuteAsync(await reader.ReadToEndAsync());
            var tenant = Guid.NewGuid(); var actor = Guid.NewGuid(); var matter = Guid.NewGuid(); var doc = Guid.NewGuid(); var version = Guid.NewGuid(); var passage = Guid.NewGuid();
            var scope = new { tenant, actor, matter, doc, version, passage, Hash = new string('a', 64) };
            await c.ExecuteAsync("""
                INSERT POLOXI.Legal_DecisionMatter VALUES(@matter,@tenant,0);
                INSERT POLOXI.Legal_MatterDocument VALUES(@doc,@matter,@tenant,0);
                INSERT POLOXI.Legal_MatterDocumentVersion VALUES(@version,@doc,1,@Hash,@tenant,0);
                INSERT POLOXI.Legal_DocumentPassage VALUES(@passage,@version,N'Patient denies pain.',N'{"page":1}',@tenant,0);
                INSERT SaaS.SaaS_TenantMembership VALUES(@actor,@tenant,N'Active',0);
                """, scope);
            var corpus = DispatchProxy.Create<ILegalDocumentCorpusRepository, UnusedCorpus>();
            var repository = new EvidenceWorkspaceRepository(factory, corpus);
            var form = new EvidenceDocumentReviewRequest { ReviewCode = "REVIEWED", QualityCode = "NONE", AllowExport = true };
            await repository.SaveDocumentAsync(tenant, actor, matter, doc, form, false);
            form.RowVersion = await c.QuerySingleAsync<byte[]>("SELECT RowVersion FROM POLOXI.Legal_EvidenceDocumentReview WHERE LegalDocumentId=@doc", scope);
            var stale = form with { Title = "stale" };
            form.Title = "first update";
            await repository.SaveDocumentAsync(tenant, actor, matter, doc, form, false);
            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SaveDocumentAsync(tenant, actor, matter, doc, stale, false));
            Assert.Equal("first update", await c.QuerySingleAsync<string>("SELECT Title FROM POLOXI.Legal_EvidenceDocumentReview WHERE LegalDocumentId=@doc", scope));
            var link = new EvidencePassageReviewRequest { LegalDocumentVersionId = version, LegalDocumentPassageId = passage, QuotedText = "Patient denies pain.", StartOffset = 0, EndOffset = 20, RelationshipCode = "SUPPORTS", ReviewCode = "CONFIRMED" };
            var review = await repository.SavePassageAsync(tenant, actor, matter, link, false);
            link.PassageReviewId = review;
            link.RowVersion = await c.QuerySingleAsync<byte[]>("SELECT RowVersion FROM POLOXI.Legal_EvidencePassageReview WHERE PassageReviewId=@review", new { review });
            var old = link with { };
            link.Assessment = "Reviewer assessment";
            await repository.SavePassageAsync(tenant, actor, matter, link, false);
            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SavePassageAsync(tenant, actor, matter, old, false));
            var invalid = link with { QuotedText = "Fabricated statement", EndOffset = 20, PassageReviewId = null };
            await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(() => repository.SavePassageAsync(tenant, actor, matter, invalid, false));
            await repository.SaveTaskAsync(tenant, actor, matter, new() { PassageReviewId = review, Title = "Obtain prior record", AssignedToUserId = actor, DueDateUtc = DateTime.UtcNow.AddDays(7), StatusCode = "OPEN", PriorityCode = "HIGH" }, false);
            var packet = await repository.CreatePacketAsync(tenant, actor, matter, new() { Title = "Reviewed packet", PacketTypeCode = "DEPOSITION" });
            var item = await repository.AddPacketItemAsync(tenant, actor, matter, packet, new() { PassageReviewId = review }, false);
            await repository.RemovePacketItemAsync(tenant, actor, matter, packet, item);
            Assert.Equal(1, await c.QuerySingleAsync<int>("SELECT CONVERT(int,IsDeleted) FROM POLOXI.Legal_EvidencePacketItem WHERE PacketItemId=@item", new { item }));
            Assert.Equal("Patient denies pain.", await c.QuerySingleAsync<string>("SELECT PassageText FROM POLOXI.Legal_DocumentPassage WHERE LegalDocumentPassageId=@passage", scope));
            Assert.Equal(8, await c.QuerySingleAsync<int>("SELECT COUNT(*) FROM POLOXI.Legal_EvidenceReviewAudit"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repository.SaveDocumentAsync(Guid.NewGuid(), actor, matter, doc, form, false));
            await c.ExecuteAsync("""
                CREATE TABLE POLOXI.Legal_MediaAsset(MediaAssetId uniqueidentifier PRIMARY KEY,DecisionMatterId uniqueidentifier,TenantId uniqueidentifier,IsDeleted bit DEFAULT 0);
                CREATE TABLE POLOXI.Legal_MediaAssetVersion(MediaAssetVersionId uniqueidentifier PRIMARY KEY,MediaAssetId uniqueidentifier,TenantId uniqueidentifier,IsDeleted bit DEFAULT 0);
                CREATE TABLE POLOXI.Legal_RetrievedProposition(RetrievedPropositionId uniqueidentifier PRIMARY KEY,DecisionMatterId uniqueidentifier,PropositionText nvarchar(4000),TenantId uniqueidentifier,IsDeleted bit DEFAULT 0);
                CREATE TABLE POLOXI.Legal_EvidenceAnchor(EvidenceAnchorId uniqueidentifier PRIMARY KEY,DecisionMatterId uniqueidentifier,MediaAssetVersionId uniqueidentifier,StartMs bigint,EndMs bigint,SpeakerLabel nvarchar(300),TranscriptSegmentRef nvarchar(300),TenantId uniqueidentifier,IsDeleted bit DEFAULT 0);
                CREATE TABLE POLOXI.Legal_PropositionEvidenceLink(PropositionEvidenceLinkId uniqueidentifier PRIMARY KEY,DecisionMatterId uniqueidentifier,RetrievedPropositionId uniqueidentifier,EvidenceAnchorId uniqueidentifier,ReviewStatusCode nvarchar(60),EvidenceRelationshipCode nvarchar(60),TenantId uniqueidentifier,IsDeleted bit DEFAULT 0,CreatedDateUtc datetime2 DEFAULT SYSUTCDATETIME(),ModifiedDateUtc datetime2,ModifiedByUserId uniqueidentifier,RowVersion rowversion);
                INSERT POLOXI.Legal_EvidenceWorkspaceOption(CategoryCode,Code,Name,SortOrder) VALUES(N'MEDIA_REVIEW',N'Confirmed',N'Confirmed',10),(N'MEDIA_REVIEW',N'Rejected',N'Rejected',20);
                """);
            var asset = Guid.NewGuid(); var mediaVersion = Guid.NewGuid(); var anchor = Guid.NewGuid(); var proposition = Guid.NewGuid(); var mediaLink = Guid.NewGuid();
            await c.ExecuteAsync("""
                INSERT POLOXI.Legal_MediaAsset VALUES(@asset,@matter,@tenant,0);
                INSERT POLOXI.Legal_MediaAssetVersion VALUES(@mediaVersion,@asset,@tenant,0);
                INSERT POLOXI.Legal_RetrievedProposition VALUES(@proposition,@matter,N'Spoken account',@tenant,0);
                INSERT POLOXI.Legal_EvidenceAnchor VALUES(@anchor,@matter,@mediaVersion,1000,2500,N'Speaker 1',N'segment-1',@tenant,0);
                INSERT POLOXI.Legal_PropositionEvidenceLink(PropositionEvidenceLinkId,DecisionMatterId,RetrievedPropositionId,EvidenceAnchorId,ReviewStatusCode,EvidenceRelationshipCode,TenantId) VALUES(@mediaLink,@matter,@proposition,@anchor,N'Pending',N'ATTRIBUTED_ASSERTION',@tenant);
                """, new { asset, mediaVersion, anchor, proposition, mediaLink, matter, tenant });
            var media = new MediaEvidenceRepository(factory);
            var timeline = Assert.Single(await media.GetTimelineAsync(tenant, matter, mediaVersion));
            Assert.Equal(1000, timeline.StartMs);
            await media.ReviewTimelineAsync(tenant, actor, matter, mediaVersion, mediaLink, new("Confirmed", timeline.RowVersion));
            await Assert.ThrowsAsync<InvalidOperationException>(() => media.ReviewTimelineAsync(tenant, actor, matter, mediaVersion, mediaLink, new("Rejected", timeline.RowVersion)));
            var current = Assert.Single(await media.GetTimelineAsync(tenant, matter, mediaVersion));
            await Assert.ThrowsAsync<InvalidOperationException>(() => media.ReviewTimelineAsync(tenant, actor, Guid.NewGuid(), mediaVersion, mediaLink, new("Rejected", current.RowVersion)));
            Assert.Empty(await media.GetTimelineAsync(Guid.NewGuid(), matter, mediaVersion));
            Assert.Equal("Confirmed", current.ReviewStatus);
            Assert.Equal(9, await c.QuerySingleAsync<int>("SELECT COUNT(*) FROM POLOXI.Legal_EvidenceReviewAudit"));
            Assert.Equal(2500, await c.QuerySingleAsync<long>("SELECT EndMs FROM POLOXI.Legal_EvidenceAnchor WHERE EvidenceAnchorId=@anchor", new { anchor }));
            await c.ExecuteAsync("CREATE TABLE POLOXI.Legal_ChatJudzMessage(ConversationId uniqueidentifier,TenantId uniqueidentifier,CreatedByUserId uniqueidentifier,MatterId uniqueidentifier,IsDeleted bit DEFAULT 0);");
            using var graphStream = migration.GetManifestResourceStream("Legal.Infrastructure.Migrations.0511_ChatEvidenceGraph.sql")!;
            using var graphReader = new StreamReader(graphStream);
            await c.ExecuteAsync(await graphReader.ReadToEndAsync());
            var graphRepository = new ChatEvidenceGraphRepository(factory);
            var graph = new ChatEvidenceGraph(Guid.NewGuid(), matter,
                [new("source", "PASSAGE", passage, "{}"), new("review", "PASSAGE_REVIEW", review, "{}")], [new("review", "source", "REVIEWS_EXCERPT")]);
            var conversation = Guid.NewGuid();
            await graphRepository.SaveAsync(tenant, actor, conversation, graph);
            Assert.Equal(2, await c.QuerySingleAsync<int>("SELECT COUNT(*) FROM POLOXI.Legal_ChatEvidenceNode"));
            Assert.Equal(1, await c.QuerySingleAsync<int>("SELECT COUNT(*) FROM POLOXI.Legal_ChatEvidenceEdge"));
            await c.ExecuteAsync("INSERT POLOXI.Legal_ChatJudzMessage VALUES(@conversation,@tenant,@other,@matter,0)", new { conversation, tenant, other = Guid.NewGuid(), matter });
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => graphRepository.SaveAsync(tenant, actor, conversation, graph with { GraphId = Guid.NewGuid() }));
            Assert.Equal(1, await c.QuerySingleAsync<int>("SELECT COUNT(*) FROM POLOXI.Legal_ChatEvidenceGraph"));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await master.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
        }
    }
    public class UnusedCorpus : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => throw new InvalidOperationException("Mutation tests must not request corpus generation.");
    }
    private sealed class LocalFactory(string connectionString) : ISqlConnectionFactory
    {
        public async Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken token = default)
        {
            var c = new SqlConnection(connectionString); await c.OpenAsync(token); return c;
        }
    }
}
