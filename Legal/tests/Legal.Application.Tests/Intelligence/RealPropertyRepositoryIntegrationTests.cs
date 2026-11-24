using System.Data;
using System.ComponentModel.DataAnnotations;
using Dapper;
using Legal.Application.Abstractions.Persistence;
using Legal.Application.Features.Intelligence.Decision;
using Legal.Infrastructure.Persistence.Repositories;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class RealPropertyRepositoryIntegrationTests
{
    [Fact]
    public async Task IsolatedValidationDatabase_RecordsAreTenantScopedAndAudited()
    {
        var connectionString = Environment.GetEnvironmentVariable("REAL_PROPERTY_TEST_SQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        var target = new SqlConnectionStringBuilder(connectionString);
        Assert.Equal("JudzRealPropertyValidation", target.InitialCatalog);
        Assert.True(target.IntegratedSecurity);
        Assert.Contains("SQLEXPRESS", target.DataSource.ToUpperInvariant());
        Assert.True(target.DataSource.StartsWith(".\\", StringComparison.Ordinal) || target.DataSource.StartsWith("localhost\\", StringComparison.OrdinalIgnoreCase) || target.DataSource.StartsWith(Environment.MachineName + "\\", StringComparison.OrdinalIgnoreCase));
        var factory = new TestFactory(connectionString!);
        var repository = new RealPropertyRepository(factory);
        var tenant = Guid.NewGuid(); var foreignTenant = Guid.NewGuid(); var actor = Guid.NewGuid(); var matter = Guid.NewGuid(); var otherMatter = Guid.NewGuid();
        using var connection = await factory.CreateOpenConnectionAsync();
        await connection.ExecuteAsync("""
            DECLARE @type uniqueidentifier=(SELECT MatterTypeId FROM POLOXI.Legal_MatterType WHERE Code='REAL_PROPERTY' AND TenantId IS NULL AND IsDeleted=0);
            DECLARE @subtype uniqueidentifier=(SELECT MatterSubtypeId FROM POLOXI.Legal_MatterSubtype WHERE MatterTypeId=@type AND Code='QUIET_TITLE' AND TenantId IS NULL AND IsDeleted=0);
            INSERT POLOXI.Legal_DecisionMatter(DecisionMatterId,Title,TenantId,MatterTypeCode,MatterTypeId,MatterSubtypeId) VALUES
            (@Matter,'RP disposable integration test',@Tenant,'REAL_PROPERTY',@type,@subtype),
            (@OtherMatter,'RP disposable second matter',@Tenant,'REAL_PROPERTY',@type,@subtype);
            """, new { Matter = matter, OtherMatter = otherMatter, Tenant = tenant });
        try
        {
            var document=Guid.NewGuid(); var otherDocument=Guid.NewGuid();
            var version=Guid.NewGuid(); var nextVersion=Guid.NewGuid(); var otherVersion=Guid.NewGuid(); var passage=Guid.NewGuid();
            await connection.ExecuteAsync("""
                INSERT POLOXI.Legal_MatterDocument(LegalDocumentId,DecisionMatterId,DocumentControlNumber,FileName,ContentType,TenantId)
                VALUES(@Document,@Matter,'RP-SOURCE','Source test.txt','text/plain',@Tenant),
                      (@OtherDocument,@OtherMatter,'RP-OTHER-SOURCE','Other matter source.txt','text/plain',@Tenant);
                INSERT POLOXI.Legal_MatterDocumentVersion(LegalDocumentVersionId,LegalDocumentId,VersionNumber,Sha256Hash,StorageReference,FileSizeBytes,MalwareStatusCode,TenantId)
                VALUES(@Version,@Document,1,REPLICATE('a',64),'test-only://rp/source/1',1,'NOT_SCANNED',@Tenant),
                      (@NextVersion,@Document,2,REPLICATE('b',64),'test-only://rp/source/2',1,'NOT_SCANNED',@Tenant),
                      (@OtherVersion,@OtherDocument,1,REPLICATE('c',64),'test-only://rp/other/1',1,'NOT_SCANNED',@Tenant);
                INSERT POLOXI.Legal_DocumentPassage(LegalDocumentPassageId,LegalDocumentVersionId,PageNumber,SequenceNumber,PassageText,ExtractionMethodCode,ContentHash,TenantId)
                VALUES(@Passage,@Version,1,1,'Test-only supplied passage','TEST',REPLICATE('d',64),@Tenant);
                """,new{Document=document,OtherDocument=otherDocument,Matter=matter,OtherMatter=otherMatter,Tenant=tenant,Version=version,NextVersion=nextVersion,OtherVersion=otherVersion,Passage=passage});
            var config = await repository.GetConfigurationAsync(tenant, matter);
            Assert.Contains(config.Sources,s=>s.SourceVersionId==version && s.SourcePassageId is null);
            Assert.Contains(config.Sources,s=>s.SourceVersionId==version && s.SourcePassageId==passage && s.PageNumber==1);
            Assert.DoesNotContain(config.Sources,s=>s.SourceVersionId==otherVersion);
            Assert.Contains(config.Sections, s => s.SectionCode == "TITLE");
            Assert.DoesNotContain(config.Sections, s => s.SectionCode == "LEASE");
            Assert.All(config.Fields.Where(f => f.DataType == "OPTION"), f => Assert.Contains(config.Options, o => o.FieldCode == f.FieldCode));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => repository.GetProfileAsync(foreignTenant, matter));
            var request = new SaveRealPropertyRecordRequest { SectionCode = "PROPERTY", Title = "Parcel record",SourceVersionId=version,SourcePassageId=passage, Values = [new RealPropertyValueDto { FieldCode = "ADDRESS", TextValue = "Test-only parcel address" }] };
            var recordId = await repository.SaveRecordAsync(tenant, actor, matter, request);
            var profile = await repository.GetProfileAsync(tenant, matter);
            Assert.NotNull(profile);
            Assert.Equal(actor, Assert.Single(profile.Records).CreatedByUserId);
            Assert.Equal(version,Assert.Single(profile.Records).SourceVersionId);
            Assert.Equal(passage,Assert.Single(profile.Records).SourcePassageId);
            await Assert.ThrowsAsync<KeyNotFoundException>(() => repository.SaveRecordAsync(foreignTenant, actor, matter, request with { RecordId = recordId }));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => repository.DeleteRecordAsync(tenant, actor, otherMatter, recordId));
            await Assert.ThrowsAsync<ValidationException>(() => repository.SaveRecordAsync(tenant, actor, matter, request with { Values = [new RealPropertyValueDto { FieldCode = "LEASE_TERMS", TextValue = "Wrong section" }] }));
            var originalVersion=Assert.Single(profile.Records).RowVersion;
            await Assert.ThrowsAsync<RealPropertyConflictException>(()=>repository.SaveRecordAsync(tenant,actor,matter,request with{RecordId=recordId}));
            await Assert.ThrowsAsync<ValidationException>(()=>repository.SaveRecordAsync(tenant,actor,matter,request with{SourceVersionId=Guid.NewGuid()}));
            await Assert.ThrowsAsync<ValidationException>(()=>repository.SaveRecordAsync(tenant,actor,matter,request with{SourceVersionId=nextVersion}));
            await Assert.ThrowsAsync<ValidationException>(()=>repository.SaveRecordAsync(tenant,actor,matter,request with{SourceVersionId=otherVersion,SourcePassageId=null}));
            await Assert.ThrowsAsync<ValidationException>(()=>repository.SaveRecordAsync(tenant,actor,matter,request with{SourceVersionId=null}));
            var sourceMismatch=await Assert.ThrowsAsync<SqlException>(()=>connection.ExecuteAsync("UPDATE POLOXI.Legal_RPRecord SET SourceVersionId=@Version WHERE TenantId=@Tenant AND RecordId=@Id",new{Version=nextVersion,Tenant=tenant,Id=recordId}));
            Assert.Equal(51004,sourceMismatch.Number);
            var matterMismatch=await Assert.ThrowsAsync<SqlException>(()=>connection.ExecuteAsync("UPDATE POLOXI.Legal_RPRecord SET SourceVersionId=@Version,SourcePassageId=NULL WHERE TenantId=@Tenant AND RecordId=@Id",new{Version=otherVersion,Tenant=tenant,Id=recordId}));
            Assert.Equal(51004,matterMismatch.Number);
            await Assert.ThrowsAsync<RealPropertyConflictException>(()=>repository.SaveSummaryAsync(tenant,actor,matter,new("No token")));
            await repository.SaveRecordAsync(tenant, actor, matter, request with { RecordId = recordId,ExpectedVersion=originalVersion,SourceVersionId=nextVersion,SourcePassageId=null, Title = "Revised parcel" });
            var auditCount=(await repository.GetChangesAsync(tenant,matter)).Count;
            await Assert.ThrowsAsync<RealPropertyConflictException>(()=>repository.SaveRecordAsync(tenant,actor,matter,request with{RecordId=recordId,ExpectedVersion=originalVersion,Title="Stale edit"}));
            await Assert.ThrowsAsync<RealPropertyConflictException>(()=>repository.DeleteRecordAsync(tenant,actor,matter,recordId,expectedVersion:originalVersion));
            Assert.Equal(auditCount,(await repository.GetChangesAsync(tenant,matter)).Count);
            var updated=(await repository.GetProfileAsync(tenant,matter))!;
            Assert.Equal("Revised parcel",Assert.Single(updated.Records).Title);
            Assert.Equal(nextVersion,Assert.Single(updated.Records).SourceVersionId);
            Assert.Null(Assert.Single(updated.Records).SourcePassageId);
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM POLOXI.Legal_RPValue WHERE TenantId=@Tenant AND RecordId=@Id AND IsDeleted=1", new { Tenant = tenant, Id = recordId }));
            await repository.DeleteRecordAsync(tenant, actor, matter, recordId,expectedVersion:Assert.Single(updated.Records).RowVersion);
            var history=await repository.GetChangesAsync(tenant,matter);
            Assert.Equal(3,history.Count);
            Assert.All(history,h=>Assert.Equal(actor,h.CreatedByUserId));
            Assert.Contains(history,h=>h.ChangeKind=="RECORD_UPDATED" && h.BeforeJson!.Contains("Parcel record") && h.AfterJson!.Contains("Revised parcel"));
            Assert.Contains(history,h=>h.ChangeKind=="RECORD_UPDATED" && h.BeforeJson!.Contains(version.ToString(),StringComparison.OrdinalIgnoreCase) && h.BeforeJson.Contains(passage.ToString(),StringComparison.OrdinalIgnoreCase) && h.AfterJson!.Contains(nextVersion.ToString(),StringComparison.OrdinalIgnoreCase));
            await Assert.ThrowsAsync<KeyNotFoundException>(()=>repository.GetChangesAsync(foreignTenant,matter));
            var immutable=await Assert.ThrowsAsync<SqlException>(()=>connection.ExecuteAsync("UPDATE POLOXI.Legal_RPChange SET ChangeKind='TAMPERED' WHERE TenantId=@Tenant",new{Tenant=tenant}));
            Assert.Equal(51003,immutable.Number);
            var wrongField=await Assert.ThrowsAsync<SqlException>(()=>connection.ExecuteAsync("INSERT POLOXI.Legal_RPValue(ValueId,RecordId,FieldCode,TextValue,TenantId) VALUES(NEWID(),@Id,'LEASE_TERMS','Wrong section',@Tenant)",new{Id=recordId,Tenant=tenant}));
            Assert.Equal(51005,wrongField.Number);
            await Assert.ThrowsAsync<SqlException>(()=>connection.ExecuteAsync("INSERT POLOXI.Legal_RPProfile(ProfileId,MatterId,TenantId) VALUES(NEWID(),@Matter,@Tenant)",new{Matter=matter,Tenant=foreignTenant}));
            Assert.Empty((await repository.GetProfileAsync(tenant, matter))!.Records);
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM POLOXI.Legal_RPRecord WHERE TenantId=@Tenant AND RecordId=@Id AND IsDeleted=1 AND ModifiedByUserId=@Actor", new { Tenant = tenant, Id = recordId, Actor = actor }));
        }
        finally
        {
            await connection.ExecuteAsync("""
                UPDATE POLOXI.Legal_RPValue SET IsDeleted=1 WHERE TenantId=@Tenant;
                UPDATE POLOXI.Legal_RPRecord SET IsDeleted=1 WHERE TenantId=@Tenant;
                UPDATE POLOXI.Legal_RPProfile SET IsDeleted=1 WHERE TenantId=@Tenant;
                UPDATE POLOXI.Legal_DocumentPassage SET IsDeleted=1 WHERE TenantId=@Tenant;
                UPDATE POLOXI.Legal_MatterDocumentVersion SET IsDeleted=1 WHERE TenantId=@Tenant;
                UPDATE POLOXI.Legal_MatterDocument SET IsDeleted=1 WHERE TenantId=@Tenant;
                UPDATE POLOXI.Legal_DecisionMatter SET IsDeleted=1 WHERE TenantId=@Tenant AND DecisionMatterId IN(@Matter,@OtherMatter);
                """, new { Tenant = tenant, Matter = matter, OtherMatter = otherMatter });
        }
    }

    private sealed class TestFactory(string connectionString) : ISqlConnectionFactory
    {
        public async Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default)
        {
            var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
    }
}
