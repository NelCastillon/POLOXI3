using System.Data;
using System.Text.Json;
using Ams.Application.Abstractions.Persistence;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Ams.Application.Tests;

public sealed class DocumentIntakeSqlIntegrationTests
{
    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task ChatDocumentLinks_EnforceOwnershipCleanScanAndRollback()
    {
        var factory = new Ams.Infrastructure.Persistence.ConnectionFactory.SqlConnectionFactory(
            Microsoft.Extensions.Options.Options.Create(new Ams.Infrastructure.Configuration.SqlOptions { ConnectionString = RequiredConnectionString() }));
        var runner = new Ams.Infrastructure.Persistence.ConnectionFactory.PromotionTransaction(factory);
        var repository = new ChatIntakeRepository(factory);
        using var probe = await factory.CreateOpenConnectionAsync();
        var parent = await probe.QueryFirstAsync<(Guid TenantId, Guid SubmissionId)>("SELECT TOP(1) TenantId,SubmissionId FROM Submissions.Submission WHERE IsDeleted=0 ORDER BY CreatedDateUtc;");
        var id = Guid.NewGuid();
        var actor = await probe.QueryFirstAsync<Guid>("SELECT TOP(1) UserId FROM IAM.[User] WHERE TenantId=@TenantId AND IsDeleted=0;", new { parent.TenantId });
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync(parent.TenantId, Guid.NewGuid(), async () =>
        {
            using var c = await factory.CreateOpenConnectionAsync();
            Assert.Equal(1, await c.ExecuteAsync(@"INSERT DMS.Document(DocumentId,TenantId,DocumentTypeCode,FileName,StoragePath,VersionNumber,StatusCode,CreatedDateUtc,CreatedByUserId,IsDeleted)
SELECT TOP(1) @id,TenantId,DocumentTypeCode,FileName,StoragePath,VersionNumber,StatusCode,SYSUTCDATETIME(),@actor,0 FROM DMS.Document WHERE TenantId=@TenantId AND IsDeleted=0;", new { id, actor, parent.TenantId }));
            var draft = new Ams.Application.Features.ChatIntake.ChatIntakeDraft { TenantId = parent.TenantId, OwnerUserId = actor, Facts = new() { DocumentIds = [id] } };
            var blocked = await repository.ResolveAsync(draft, null, CancellationToken.None);
            Assert.Empty(blocked.Documents);
            await c.ExecuteAsync(@"INSERT DMS.IntakeMalwareScan(TenantId,DocumentId,StoragePath,ProviderCode,StatusCode,ScanCompletedDateUtc)
SELECT TenantId,DocumentId,StoragePath,N'TEST',N'CLEAN',SYSUTCDATETIME() FROM DMS.Document WHERE DocumentId=@id;", new { id });
            var clean = await repository.ResolveAsync(draft, null, CancellationToken.None);
            Assert.Single(clean.Documents);
            draft.OwnerUserId = Guid.NewGuid();
            Assert.Empty((await repository.ResolveAsync(draft, null, CancellationToken.None)).Documents);
            draft.OwnerUserId = actor;
            draft.TenantId = Guid.NewGuid();
            Assert.Empty((await repository.ResolveAsync(draft, null, CancellationToken.None)).Documents);
            draft.TenantId = parent.TenantId;
            await repository.LinkDocumentsAsync(draft, parent.SubmissionId, CancellationToken.None);
            Assert.Equal(parent.SubmissionId, await c.ExecuteScalarAsync<Guid>("SELECT EntityId FROM DMS.Document WHERE DocumentId=@id;", new { id }));
            Assert.Empty((await repository.ResolveAsync(draft, null, CancellationToken.None)).Documents);
            await Assert.ThrowsAsync<SqlException>(() => repository.LinkDocumentsAsync(draft, parent.SubmissionId, CancellationToken.None));
            return await Task.FromException<bool>(new InvalidOperationException("Rollback document test"));
        }, CancellationToken.None));
        Assert.Equal(0, await probe.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM DMS.Document WHERE DocumentId=@id;", new { id }));
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task ChatFollowUpTask_UsesExistingWriterAndRollsBack()
    {
        SqlMapper.AddTypeHandler(new Ams.Infrastructure.Persistence.TypeHandlers.DateOnlyTypeHandler());
        var factory = new Ams.Infrastructure.Persistence.ConnectionFactory.SqlConnectionFactory(
            Microsoft.Extensions.Options.Options.Create(new Ams.Infrastructure.Configuration.SqlOptions { ConnectionString = RequiredConnectionString() }));
        var runner = new Ams.Infrastructure.Persistence.ConnectionFactory.PromotionTransaction(factory);
        using var connection = await factory.CreateOpenConnectionAsync();
        var parent = await connection.QueryFirstAsync<(Guid TenantId, Guid SubmissionId)>("SELECT TOP(1) TenantId,SubmissionId FROM Submissions.Submission WHERE IsDeleted=0 ORDER BY CreatedDateUtc;");
        var priority = await connection.QueryFirstAsync<string>("SELECT TOP(1) PriorityCode FROM Master.TaskPriority ORDER BY SortOrder;");
        Guid taskId = Guid.Empty;
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync(parent.TenantId, Guid.NewGuid(), async () =>
        {
            taskId = await new SubmissionRepository(factory).CreateFollowUpTaskAsync(parent.SubmissionId,
                new Ams.Application.Features.Submissions.CreateSubmissionFollowUpTaskRequest(parent.TenantId, "Chat rollback test", null, priority, null, null, null));
            var task = await new Ams.Infrastructure.Persistence.Repositories.TaskItemRepository(factory).GetByIdAsync(parent.TenantId, taskId);
            Assert.NotNull(task);
            Assert.Equal(parent.SubmissionId, task.RelatedEntityId);
            Assert.Equal(parent.TenantId, task.TenantId);
            return await Task.FromException<bool>(new InvalidOperationException("Rollback follow-up test"));
        }, CancellationToken.None));
        Assert.NotEqual(Guid.Empty, taskId);
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM OPS.TaskItem WHERE TaskItemId=@taskId;", new { taskId }));
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task ChatRelationships_AreDatabaseGroundedAndCannotBypassHandlers()
    {
        var factory = new TestConnectionFactory(RequiredConnectionString());
        var repository = new ChatIntakeRepository(factory);
        var schema = await repository.GetSubmissionSchemaAsync(CancellationToken.None);
        Assert.Contains(schema, field => field.TableName == "Submissions.Submission" && field.ColumnName == "Description" && field.MaxLength == 4000);
        Assert.Contains(schema, field => field.TableName == "Submissions.QuoteRequest" && field.ColumnName == "SubmissionId");
        Assert.Contains(schema, field => string.Equals(field.TableName, "OPS.TaskItem", StringComparison.OrdinalIgnoreCase) && field.ColumnName == "RelatedEntityId");
        using var connection = await factory.CreateOpenConnectionAsync();
        var tenantId = await connection.QueryFirstAsync<Guid>("SELECT TOP(1) TenantId FROM Client.Account WHERE IsDeleted=0;");
        var draft = new Ams.Application.Features.ChatIntake.ChatIntakeDraft
        {
            TenantId = tenantId,
            Facts = new()
            {
                PriorityCode = Guid.NewGuid().ToString("N"), EffectiveDate = DateTime.UtcNow.Date,
                ExpirationDate = DateTime.UtcNow.Date.AddDays(-1),
                RelationshipRequests = [new() { TableName = "Submissions.QuoteRequest", Action = "create", Instruction = "Request pricing", SourceQuote = "Request pricing", Values = new() { ["NotAColumn"] = "test" } }]
            }
        };
        var resolution = await repository.ResolveAsync(draft, null, CancellationToken.None);
        Assert.False(resolution.CanCreate);
        Assert.Contains(resolution.Blockers, message => message.Contains("authorized workflow handler"));
        Assert.Contains(resolution.Blockers, message => message.Contains("not a verified database field"));
        Assert.Contains(resolution.Blockers, message => message.Contains("expiration must be after"));
        Assert.Contains(resolution.Blockers, message => message.Contains("active configured submission priority"));
        Assert.Null(draft.Facts.Notes);
        var prompt = await repository.GetPromptAsync(Guid.NewGuid(), CancellationToken.None);
        using var output = JsonDocument.Parse(prompt.OutputSchemaJson);
        Assert.True(output.RootElement.GetProperty("properties").TryGetProperty("relationshipRequests", out _));
        Assert.True(output.RootElement.GetProperty("properties").TryGetProperty("followUpTasks", out _));
        draft.Facts.ProducerName = Guid.NewGuid().ToString("N");
        draft.Facts.CsrName = Guid.NewGuid().ToString("N");
        draft.Facts.FollowUpTasks = [new() { Title = "Test follow-up", SourceQuote = "Create test follow-up", PriorityCode = Guid.NewGuid().ToString("N"), AssignedToUserId = Guid.NewGuid() }];
        var invalid = await repository.ResolveAsync(draft, null, CancellationToken.None);
        Assert.Contains(invalid.Blockers, message => message.Contains("Clarify the Producer"));
        Assert.Contains(invalid.Blockers, message => message.Contains("Clarify the CSR"));
        Assert.Contains(invalid.Blockers, message => message.Contains("configured task priority"));
        Assert.Contains(invalid.Blockers, message => message.Contains("assignee is not an active tenant user"));
        draft.Facts.FollowUpTasks[0].PriorityCode = await connection.QueryFirstAsync<string>("SELECT TOP(1) PriorityCode FROM Master.TaskPriority ORDER BY SortOrder;");
        draft.Facts.FollowUpTasks[0].AssignedToUserId = null;
        var validTask = await repository.ResolveAsync(draft, null, CancellationToken.None);
        Assert.DoesNotContain(validTask.Blockers, message => message.StartsWith("Follow-up task"));
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task ChatContact_UsesConfiguredDefaultsDetectsDuplicatesAndRollsBack()
    {
        var factory = new Ams.Infrastructure.Persistence.ConnectionFactory.SqlConnectionFactory(
            Microsoft.Extensions.Options.Options.Create(new Ams.Infrastructure.Configuration.SqlOptions { ConnectionString = RequiredConnectionString() }));
        var runner = new Ams.Infrastructure.Persistence.ConnectionFactory.PromotionTransaction(factory);
        var repository = new ChatIntakeRepository(factory);
        using var connection = await factory.CreateOpenConnectionAsync();
        var account = await connection.QueryFirstAsync<(Guid TenantId, Guid AccountId, string AccountName)>("SELECT TOP(1) TenantId,AccountId,AccountName FROM Client.Account WHERE IsDeleted=0 ORDER BY CreatedDateUtc;");
        var draft = new Ams.Application.Features.ChatIntake.ChatIntakeDraft
        {
            TenantId = account.TenantId, ContextAccountId = account.AccountId,
            Facts = new() { BusinessName = account.AccountName, NewContact = new() { FirstName = "ContactTest", LastName = Guid.NewGuid().ToString("N") } }
        };
        Guid contactId = Guid.Empty;
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync(account.TenantId, Guid.NewGuid(), async () =>
        {
            await repository.AcquireCreationLockAsync(account.TenantId, CancellationToken.None);
            var preview = await repository.ResolveAsync(draft, null, CancellationToken.None);
            Assert.NotNull(preview.ContactTypeCode);
            Assert.True(preview.ContactStatusCodeId > 0);
            Assert.DoesNotContain(preview.Blockers, message => message.StartsWith("New contact:") || message.Contains("matching contact"));
            var writer = new ContactRepository(factory);
            var request = new Ams.Application.Features.Contacts.CreateContactRequest
            {
                TenantId = account.TenantId, AccountId = account.AccountId,
                FirstName = draft.Facts.NewContact.FirstName!, LastName = draft.Facts.NewContact.LastName!,
                ContactTypeCode = preview.ContactTypeCode!, StatusCode = preview.ContactStatusCode!, StatusCodeId = preview.ContactStatusCodeId!.Value
            };
            contactId = await writer.CreateAsync(request);
            var duplicate = await repository.ResolveAsync(draft, null, CancellationToken.None);
            Assert.Contains(duplicate.Blockers, message => message.Contains("matching contact name or email"));
            request.TenantId = Guid.NewGuid();
            await Assert.ThrowsAsync<SqlException>(() => writer.CreateAsync(request));
            return await Task.FromException<bool>(new InvalidOperationException("Rollback contact test"));
        }, CancellationToken.None));
        Assert.NotEqual(Guid.Empty, contactId);
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Client.Contact WHERE ContactId=@contactId;", new { contactId }));
        var prompt = await repository.GetPromptAsync(account.TenantId, CancellationToken.None);
        using var schema = JsonDocument.Parse(prompt.OutputSchemaJson);
        Assert.True(schema.RootElement.GetProperty("properties").TryGetProperty("newContact", out _));
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task ChatPrompt_RepairIsValidIdempotentAndLoadable()
    {
        var factory = new TestConnectionFactory(RequiredConnectionString());
        using var connection = await factory.CreateOpenConnectionAsync();
        var assembly = typeof(ChatIntakeRepository).Assembly;
        using var stream = assembly.GetManifestResourceStream("Ams.Infrastructure.Migrations.0173_ChatIntakeSchemaRepair.sql")!;
        using var reader = new StreamReader(stream);
        var sql = await reader.ReadToEndAsync();
        var marker = "DECLARE @BrokenSchema nvarchar(max) = N'";
        var start = sql.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        var broken = sql[start..sql.IndexOf("';", start, StringComparison.Ordinal)];
        Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse(broken));
        using var repaired = JsonDocument.Parse(broken + "}");
        Assert.Equal("object", repaired.RootElement.GetProperty("type").GetString());
        Assert.Equal("array", repaired.RootElement.GetProperty("properties").GetProperty("provenance").GetProperty("type").GetString());
        using var transaction = connection.BeginTransaction();
        try
        {
            Assert.Equal(0, await connection.ExecuteAsync(sql, transaction: transaction));
            Assert.Equal(0, await connection.ExecuteAsync(sql, transaction: transaction));
        }
        finally { transaction.Rollback(); }
        var prompt = await new ChatIntakeRepository(factory).GetPromptAsync(Guid.NewGuid(), CancellationToken.None);
        using var stored = JsonDocument.Parse(prompt.OutputSchemaJson);
        Assert.Equal("object", stored.RootElement.GetProperty("type").GetString());
        Assert.True(stored.RootElement.GetProperty("properties").TryGetProperty("businessName", out _));
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task ChatCreationLock_RequiresTransactionAndReleasesAfterCommitOrRollback()
    {
        var factory = new Ams.Infrastructure.Persistence.ConnectionFactory.SqlConnectionFactory(
            Microsoft.Extensions.Options.Options.Create(new Ams.Infrastructure.Configuration.SqlOptions { ConnectionString = RequiredConnectionString() }));
        var runner = new Ams.Infrastructure.Persistence.ConnectionFactory.PromotionTransaction(factory);
        var repository = new ChatIntakeRepository(factory);
        var tenantId = Guid.NewGuid();
        await Assert.ThrowsAsync<SqlException>(() => repository.AcquireCreationLockAsync(tenantId, CancellationToken.None));
        const string acquire = "DECLARE @result int; EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=0; SELECT @result;";

        foreach (var rollback in new[] { false, true })
        {
            async Task<bool> LockedAction()
            {
                await repository.AcquireCreationLockAsync(tenantId, CancellationToken.None);
                using var independent = new SqlConnection(RequiredConnectionString());
                await independent.OpenAsync();
                using var competing = independent.BeginTransaction();
                var denied = await independent.ExecuteScalarAsync<int>(acquire,
                    new { resource = $"ChatIntakeCreation:{tenantId:D}" }, competing);
                Assert.True(denied < 0);
                var otherTenant = await independent.ExecuteScalarAsync<int>(acquire,
                    new { resource = $"ChatIntakeCreation:{Guid.NewGuid():D}" }, competing);
                Assert.True(otherTenant >= 0);
                competing.Rollback();
                if (rollback) throw new InvalidOperationException("Rollback chat creation lock test");
                return true;
            }

            if (rollback)
                await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync(tenantId, Guid.NewGuid(), LockedAction, CancellationToken.None));
            else
                Assert.True(await runner.ExecuteAsync(tenantId, Guid.NewGuid(), LockedAction, CancellationToken.None));

            using var probe = new SqlConnection(RequiredConnectionString());
            await probe.OpenAsync();
            using var probeTransaction = probe.BeginTransaction();
            var released = await probe.ExecuteScalarAsync<int>(acquire,
                new { resource = $"ChatIntakeCreation:{tenantId:D}" }, probeTransaction);
            Assert.True(released >= 0);
            probeTransaction.Rollback();
        }
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task ChatDraft_EnforcesOwnershipVersionAndExplicitDecisionClearing()
    {
        var factory = new TestConnectionFactory(RequiredConnectionString());
        var repository = new ChatIntakeRepository(factory);
        using var connection = await factory.CreateOpenConnectionAsync();
        var account = await connection.QueryFirstAsync<(Guid TenantId, Guid AccountId, string AccountName)>(
            "SELECT TOP(1) TenantId,AccountId,AccountName FROM Client.Account WHERE IsDeleted=0 ORDER BY CreatedDateUtc;");
        var userId = Guid.NewGuid();
        var options = await repository.GetOptionsAsync(account.TenantId, CancellationToken.None);
        var inputKind = options.First(option => option.OptionGroup == "InputKind").OptionCode;
        var id = await repository.StartAsync(account.TenantId, userId,
            new Ams.Application.Features.ChatIntake.ChatIntakeStartRequest(inputKind, account.AccountId), CancellationToken.None);
        try
        {
            Assert.Null(await repository.GetAsync(account.TenantId, Guid.NewGuid(), id, CancellationToken.None));
            Assert.Null(await repository.GetAsync(Guid.NewGuid(), userId, id, CancellationToken.None));
            var draft = Assert.IsType<Ams.Application.Features.ChatIntake.ChatIntakeDraft>(
                await repository.GetAsync(account.TenantId, userId, id, CancellationToken.None));
            draft.Facts.BusinessName = account.AccountName;
            draft.Facts.EffectiveDate = DateTime.UtcNow.Date.AddYears(1);
            draft.Facts.TransactionTypeCode = options.First(option => option.OptionGroup == "TransactionType").OptionCode;
            draft.Facts.State = await connection.QueryFirstAsync<string>("SELECT TOP(1) OptionCode FROM Submissions.SubmissionReferenceOption WHERE TenantId=@TenantId AND OptionGroup=N'RiskState' AND IsActive=1 AND IsDeleted=0;", new { account.TenantId });
            var lob = await connection.QueryFirstAsync<string>("SELECT TOP(1) LobName FROM Agency.LineOfBusiness WHERE TenantId=@TenantId AND IsActive=1 AND IsDeleted=0 ORDER BY LobName;", new { account.TenantId });
            draft.Facts.LinesOfBusiness = [lob];
            draft.Resolution.AccountId = account.AccountId;
            var cleared = await repository.ResolveAsync(draft,
                new(null, null, null, true, true, false, 0), CancellationToken.None);
            Assert.Null(cleared.AccountId);
            Assert.True(cleared.CreateNewAccount);
            Assert.DoesNotContain(cleared.Blockers, blocker => blocker.Contains("not both", StringComparison.OrdinalIgnoreCase));
            var selected = await repository.ResolveAsync(draft,
                new(account.AccountId, null, null, false, true, false, 0), CancellationToken.None);
            Assert.Equal(account.AccountId, selected.AccountId);
            draft.Facts.AccountNumber = await connection.QuerySingleAsync<string>("SELECT AccountNumber FROM Client.Account WHERE TenantId=@TenantId AND AccountId=@AccountId;", new { account.TenantId, account.AccountId });
            draft.ContextAccountId = null;
            draft.Resolution = new();
            var numbered = await repository.ResolveAsync(draft, null, CancellationToken.None);
            Assert.Equal(account.AccountId, numbered.AccountId);
            Assert.Single(numbered.CanonicalLobNames);
            var lobCode = await connection.QueryFirstAsync<string>("SELECT LobCode FROM Agency.LineOfBusiness WHERE TenantId=@TenantId AND LobName=@lob AND IsActive=1 AND IsDeleted=0;", new { account.TenantId, lob });
            draft.Facts.LinesOfBusiness.Add(lobCode);
            var canonical = await repository.ResolveAsync(draft, null, CancellationToken.None);
            Assert.Single(canonical.LobIds);
            Assert.Single(canonical.CanonicalLobNames);
            draft.Facts.BusinessName = "Mismatch regression insured";
            var conflict = await repository.ResolveAsync(draft, null, CancellationToken.None);
            Assert.False(conflict.CanCreate);
            Assert.Contains(conflict.Blockers, blocker => blocker.Contains("account number and named insured", StringComparison.OrdinalIgnoreCase));
            draft.Facts.BusinessName = account.AccountName;
            draft.Resolution = selected;
            await repository.SaveAsync(draft, 0, "Regression evidence", "Review required", CancellationToken.None);
            var saved = await repository.GetAsync(account.TenantId, userId, id, CancellationToken.None);
            Assert.Equal(1, saved!.Version);
            Assert.Equal(2, saved.Messages.Count);
            Assert.Null(saved.ContextAccountId);
            await Assert.ThrowsAsync<SqlException>(() => repository.SaveAsync(draft, 0, "Stale", "Must not persist", CancellationToken.None));
            saved = await repository.GetAsync(account.TenantId, userId, id, CancellationToken.None);
            Assert.Equal(1, saved!.Version);
            Assert.Equal(2, saved.Messages.Count);
        }
        finally
        {
            await connection.ExecuteAsync("DELETE Submissions.ChatIntakeMessage WHERE ChatIntakeDraftId=@id; DELETE Submissions.ChatIntakeDraft WHERE ChatIntakeDraftId=@id;", new { id });
        }
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task AccountNumberAllocator_UsesConfigurationAndRollsBackWithPromotion()
    {
        var factory = new Ams.Infrastructure.Persistence.ConnectionFactory.SqlConnectionFactory(
            Microsoft.Extensions.Options.Options.Create(new Ams.Infrastructure.Configuration.SqlOptions { ConnectionString = RequiredConnectionString() }));
        var runner = new Ams.Infrastructure.Persistence.ConnectionFactory.PromotionTransaction(factory);
        var tenantId = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync<int>(tenantId, Guid.NewGuid(), async () =>
        {
            using var connection = await factory.CreateOpenConnectionAsync();
            await connection.ExecuteAsync("INSERT Client.AccountNumberConfiguration(AccountNumberConfigurationId,TenantId,Prefix,NextNumber,PaddingLength) VALUES(NEWID(),@tenantId,N'TEST-',41,4);", new { tenantId });
            const string allocate = "DECLARE @Number nvarchar(50); EXEC Client.AllocateAccountNumber @tenantId,NULL,@Number OUTPUT; SELECT @Number;";
            Assert.Equal("TEST-0041", await connection.ExecuteScalarAsync<string>(allocate, new { tenantId }));
            Assert.Equal("TEST-0042", await connection.ExecuteScalarAsync<string>(allocate, new { tenantId }));
            Assert.Equal(43, await connection.ExecuteScalarAsync<long>("SELECT NextNumber FROM Client.AccountNumberConfiguration WHERE TenantId=@tenantId;", new { tenantId }));
            throw new InvalidOperationException("Roll back allocator regression");
        }, CancellationToken.None));
        using var probe = await factory.CreateOpenConnectionAsync();
        Assert.Equal(0, await probe.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Client.AccountNumberConfiguration WHERE TenantId=@tenantId;", new { tenantId }));
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task LegacyPromotionRecovery_RequiresUnchangedStagingOnlyFailure()
    {
        var connectionString = RequiredConnectionString();
        var seed = await SeedAsync(connectionString, 0);
        var factory = new Ams.Infrastructure.Persistence.ConnectionFactory.SqlConnectionFactory(
            Microsoft.Extensions.Options.Options.Create(new Ams.Infrastructure.Configuration.SqlOptions { ConnectionString = connectionString }));
        var runner = new Ams.Infrastructure.Persistence.ConnectionFactory.PromotionTransaction(factory);
        var repository = new DocumentIntakeRepository(factory);
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync<int>(seed.TenantId, seed.SessionId, async () =>
            {
                using var connection = await factory.CreateOpenConnectionAsync();
                await connection.ExecuteAsync("UPDATE DMS.IntakeSession SET StatusCode=N'READY' WHERE TenantId=@TenantId AND IntakeSessionId=@SessionId;", new { seed.TenantId, seed.SessionId });
                const string payload = "{\"BusinessName\":\"Recovery test\"}";
                var stagingId = await new SubmissionIntakeRepository(factory).CreateAsync(new Ams.Application.Features.SubmissionIntake.CreateSubmissionIntakeRequest
                {
                    TenantId = seed.TenantId,
                    Source = "Test",
                    BusinessName = $"Recovery-{seed.SessionId:N}",
                    LineOfBusiness = "Test",
                    RawPayload = payload,
                    SourceIdempotencyKey = $"AI-DOCUMENT-INTAKE:{seed.SessionId:D}:SUBMISSION",
                    CreatedByUserId = Guid.NewGuid()
                });
                var command = new Ams.Application.Features.DocumentIntake.PromoteDocumentIntakeCommand(seed.TenantId, seed.SessionId, null, false, "recovery-test", "Test", Guid.NewGuid().ToString("N"), Guid.NewGuid(), new byte[8]);
                var promotion = await repository.BeginPromotionAsync(command, payload);
                await repository.UpdatePromotionProgressAsync(seed.TenantId, promotion.IntakePromotionId, stagingId, null, null, null, "Invalid column name 'TaxId'.\r\nInvalid column name 'NaicsCode'.");
                Assert.True(await repository.CanRecoverStagingOnlyPromotionAsync(seed.TenantId, seed.SessionId, promotion.IntakePromotionId, payload));
                Assert.False(await repository.CanRecoverStagingOnlyPromotionAsync(Guid.NewGuid(), seed.SessionId, promotion.IntakePromotionId, payload));
                Assert.False(await repository.CanRecoverStagingOnlyPromotionAsync(seed.TenantId, seed.SessionId, promotion.IntakePromotionId, "{}"));
                await connection.ExecuteAsync("UPDATE Submissions.SubmissionIntake SET RawPayload=N'{}' WHERE IntakeId=@stagingId;", new { stagingId });
                Assert.False(await repository.CanRecoverStagingOnlyPromotionAsync(seed.TenantId, seed.SessionId, promotion.IntakePromotionId, payload));
                await connection.ExecuteAsync("UPDATE Submissions.SubmissionIntake SET RawPayload=@payload WHERE IntakeId=@stagingId;", new { stagingId, payload });
                await repository.UpdatePromotionProgressAsync(seed.TenantId, promotion.IntakePromotionId, stagingId, null, null, null, "An unknown failure");
                Assert.False(await repository.CanRecoverStagingOnlyPromotionAsync(seed.TenantId, seed.SessionId, promotion.IntakePromotionId, payload));
                await repository.UpdatePromotionProgressAsync(seed.TenantId, promotion.IntakePromotionId, stagingId, Guid.NewGuid(), null, null, "Invalid column name 'TaxId'.\nInvalid column name 'NaicsCode'.");
                Assert.False(await repository.CanRecoverStagingOnlyPromotionAsync(seed.TenantId, seed.SessionId, promotion.IntakePromotionId, payload));
                throw new InvalidOperationException("Roll back recovery test records");
            }, CancellationToken.None));
        }
        finally { await CleanupAsync(connectionString, seed); }
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task PromotionProgress_RemainsVisibleAcrossBusinessRollbackAndDetectsInterruption()
    {
        var connectionString = RequiredConnectionString();
        var seed = await SeedAsync(connectionString, 0);
        var factory = new Ams.Infrastructure.Persistence.ConnectionFactory.SqlConnectionFactory(
            Microsoft.Extensions.Options.Options.Create(new Ams.Infrastructure.Configuration.SqlOptions { ConnectionString = connectionString }));
        var runner = new Ams.Infrastructure.Persistence.ConnectionFactory.PromotionTransaction(factory);
        var repository = new DocumentIntakeRepository(factory);
        var command = new Ams.Application.Features.DocumentIntake.PromoteDocumentIntakeCommand(seed.TenantId, seed.SessionId, null, false, "progress-regression", "Test", Guid.NewGuid().ToString("N"), Guid.NewGuid(), new byte[8]);
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync<int>(seed.TenantId, seed.SessionId, async () =>
            {
                await repository.StartLivePromotionProgressAsync(command);
                await repository.SetLivePromotionProgressAsync(command, 3, "PROCESSING", null, null);
                var live = await repository.GetLivePromotionProgressAsync(seed.TenantId, seed.SessionId);
                Assert.Equal("PROCESSING", live.StatusCode);
                Assert.Equal(3, live.CurrentStage);
                Assert.Equal(6, live.Stages.Count);
                Assert.Equal(command.CorrelationId, live.CorrelationId);
                var otherTenant = await repository.GetLivePromotionProgressAsync(Guid.NewGuid(), seed.SessionId);
                Assert.Equal("NOT_STARTED", otherTenant.StatusCode);
                throw new InvalidOperationException("Injected rollback");
            }, CancellationToken.None));
            var interrupted = await repository.GetLivePromotionProgressAsync(seed.TenantId, seed.SessionId);
            Assert.Equal("INTERRUPTED", interrupted.StatusCode);
            await repository.SetLivePromotionProgressAsync(command, 3, "FAILED", "Injected rollback", null);
            var failed = await repository.GetLivePromotionProgressAsync(seed.TenantId, seed.SessionId);
            Assert.Equal("FAILED", failed.StatusCode);
            Assert.Equal("Injected rollback", failed.Message);
            var retry = command with { CorrelationId = Guid.NewGuid().ToString("N") };
            await runner.ExecuteAsync(seed.TenantId, seed.SessionId, async () =>
            {
                await repository.StartLivePromotionProgressAsync(retry);
                await repository.SetLivePromotionProgressAsync(command, 6, "COMPLETED", "Stale attempt", Guid.NewGuid());
                var current = await repository.GetLivePromotionProgressAsync(seed.TenantId, seed.SessionId);
                Assert.Equal(retry.CorrelationId, current.CorrelationId);
                Assert.Equal(1, current.CurrentStage);
                Assert.Null(current.TargetEntityId);
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            using var connection = await factory.CreateOpenConnectionAsync();
            await connection.ExecuteAsync("DELETE DMS.IntakePromotionProgress WHERE TenantId=@TenantId;", new { seed.TenantId });
            await CleanupAsync(connectionString, seed);
        }
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task PromotionTransaction_RollsBackNestedCommitsAndSerializesAttempts()
    {
        var factory = new Ams.Infrastructure.Persistence.ConnectionFactory.SqlConnectionFactory(
            Microsoft.Extensions.Options.Options.Create(new Ams.Infrastructure.Configuration.SqlOptions { ConnectionString = RequiredConnectionString() }));
        var runner = new Ams.Infrastructure.Persistence.ConnectionFactory.PromotionTransaction(factory);
        var tenant = Guid.NewGuid();
        var session = Guid.NewGuid();
        using var probe = await factory.CreateOpenConnectionAsync();
        await probe.ExecuteAsync("CREATE TABLE ##PromotionAtomicityProbe (Id uniqueidentifier NOT NULL PRIMARY KEY);");
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync<int>(tenant, session, async () =>
            {
                using var connection = await factory.CreateOpenConnectionAsync();
                using var nested = connection.BeginTransaction();
                await connection.ExecuteAsync("INSERT ##PromotionAtomicityProbe VALUES(@Id);", new { Id = session }, nested);
                nested.Commit();
                Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM ##PromotionAtomicityProbe;"));
                throw new InvalidOperationException("Injected stage failure");
            }, CancellationToken.None));
            Assert.Equal(0, await probe.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM ##PromotionAtomicityProbe;"));
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var running = runner.ExecuteAsync(tenant, session, async () => { entered.SetResult(); await release.Task; return 1; }, CancellationToken.None);
            await entered.Task;
            try
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync(tenant, session, () => Task.FromResult(2), CancellationToken.None));
            }
            finally { release.SetResult(); await running; }
            Assert.Equal(3, await runner.ExecuteAsync(tenant, session, async () =>
            {
                using var connection = await factory.CreateOpenConnectionAsync();
                await connection.ExecuteAsync("INSERT ##PromotionAtomicityProbe VALUES(@Id);", new { Id = session });
                return 3;
            }, CancellationToken.None));
            Assert.Equal(1, await probe.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM ##PromotionAtomicityProbe;"));
        }
        finally { await probe.ExecuteAsync("DROP TABLE ##PromotionAtomicityProbe;"); }
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task PromotionAccountCreation_CompilesAgainstSchemaBeforeStatusValidation()
    {
        var repository = new AccountRepository(new TestConnectionFactory(RequiredConnectionString()));
        var exception = await Assert.ThrowsAsync<SqlException>(() => repository.CreateAsync(new Ams.Application.Features.Accounts.CreateAccountRequest
        {
            TenantId = Guid.NewGuid(),
            AccountName = "Schema regression test - must not be inserted",
            StatusCode = "INVALID-REGRESSION-STATUS"
        }));
        Assert.Equal(51000, exception.Number);
        Assert.Contains("active GENERAL status", exception.Message);
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task PromotionAccountMatching_UsesDeclaredRankedTemporaryTable()
    {
        var repository = new SearchMatchingRepository(new TestConnectionFactory(RequiredConnectionString()));
        var candidates = await repository.GetCandidatesAsync(Guid.NewGuid(), "Account",
            new Dictionary<string, string?> { ["CompanyName"] = "promotion-candidate-regression" }, 10);
        Assert.Empty(candidates);
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task PromotionLookup_UsesExistingSchemaAndReturnsNullForUnknownSession()
    {
        var repository = new DocumentIntakeRepository(new TestConnectionFactory(RequiredConnectionString()));
        var result = await repository.GetPromotionAsync(Guid.NewGuid(), Guid.NewGuid(), "promotion-lookup-regression");
        Assert.Null(result);
    }

    [SqlIntegrationFact]
    [Trait("Category","SqlIntegration")]
    public async Task ConcurrentWorkers_LeaseEachWorkItemOnce()
    {
        var connectionString=RequiredConnectionString();var factory=new TestConnectionFactory(connectionString);var repository=new DocumentIntakeRepository(factory);var seed=await SeedAsync(connectionString);
        try
        {
            var leases=await Task.WhenAll(Enumerable.Range(0,8).Select(index=>repository.LeaseWorkItemsAsync($"test-worker-{index}",5,TimeSpan.FromMinutes(5))));
            var ids=leases.SelectMany(items=>items).Select(item=>item.IntakeWorkItemId).ToArray();
            Assert.Equal(ids.Length,ids.Distinct().Count());
            Assert.All(ids,id=>Assert.Contains(id,seed.WorkItemIds));
            await using var connection=new SqlConnection(connectionString);await connection.OpenAsync();
            var attemptCounts=(await connection.QueryAsync<int>("SELECT AttemptCount FROM DMS.IntakeWorkItem WHERE TenantId=@TenantId AND IntakeSessionId=@SessionId",new{seed.TenantId,SessionId=seed.SessionId})).ToArray();
            Assert.Equal(seed.WorkItemIds.Count,attemptCounts.Length);
            Assert.All(attemptCounts,count=>Assert.InRange(count,0,1));
        }
        finally{await CleanupAsync(connectionString,seed);}
    }

    [SqlIntegrationFact]
    [Trait("Category","SqlIntegration")]
    public async Task ExpiredProcessingLease_IsRecoveredAfterWorkerCrash()
    {
        var connectionString=RequiredConnectionString();var factory=new TestConnectionFactory(connectionString);var repository=new DocumentIntakeRepository(factory);var seed=await SeedAsync(connectionString,1);
        try
        {
            var first=(await repository.LeaseWorkItemsAsync("crashed-worker",1,TimeSpan.FromSeconds(1))).Single();
            await using(var connection=new SqlConnection(connectionString)){await connection.OpenAsync();await connection.ExecuteAsync("UPDATE DMS.IntakeWorkItem SET LeaseExpiresDateUtc=DATEADD(SECOND,-1,SYSUTCDATETIME()) WHERE IntakeWorkItemId=@Id",new{Id=first.IntakeWorkItemId});}
            var recovered=(await repository.LeaseWorkItemsAsync("recovery-worker",1,TimeSpan.FromMinutes(5))).Single();
            Assert.Equal(first.IntakeWorkItemId,recovered.IntakeWorkItemId);
            Assert.Equal(2,recovered.AttemptCount);
        }
        finally{await CleanupAsync(connectionString,seed);}
    }

    private static string RequiredConnectionString()=>SqlIntegrationConnection.GetRequired();
    private static async Task<Seed> SeedAsync(string connectionString,int count=20)
    {
        var tenantId=Guid.NewGuid();var sessionId=Guid.NewGuid();var ids=Enumerable.Range(0,count).Select(_=>Guid.NewGuid()).ToArray();await using var connection=new SqlConnection(connectionString);await connection.OpenAsync();await connection.ExecuteAsync("INSERT DMS.IntakeSession(IntakeSessionId,TenantId,SessionNumber,IdempotencyKey,ModuleCode,EntryPointCode,StatusCode,PriorityCode,CorrelationId) VALUES(@SessionId,@TenantId,@Number,@Key,N'SUBMISSION',N'TEST',N'QUEUED',N'NORMAL',@Correlation)",new{SessionId=sessionId,TenantId=tenantId,Number=$"TEST-{sessionId:N}",Key=$"TEST:{sessionId:N}",Correlation=sessionId.ToString("N")});foreach(var id in ids)await connection.ExecuteAsync("INSERT DMS.IntakeWorkItem(IntakeWorkItemId,TenantId,IntakeSessionId,WorkTypeCode,StatusCode,IdempotencyKey,SequenceNumber,CorrelationId) VALUES(@Id,@TenantId,@SessionId,N'VALIDATION',N'PENDING',@Key,1,@Correlation)",new{Id=id,TenantId=tenantId,SessionId=sessionId,Key=$"TEST:{id:N}",Correlation=sessionId.ToString("N")});return new(tenantId,sessionId,ids);
    }

    private static async Task CleanupAsync(string connectionString,Seed seed){await using var connection=new SqlConnection(connectionString);await connection.OpenAsync();await connection.ExecuteAsync("DELETE DMS.IntakeWorkAttempt WHERE TenantId=@TenantId; DELETE DMS.IntakeWorkItem WHERE TenantId=@TenantId; DELETE DMS.IntakeSession WHERE TenantId=@TenantId;",new{seed.TenantId});}
    private sealed record Seed(Guid TenantId,Guid SessionId,IReadOnlyCollection<Guid> WorkItemIds);
    private sealed class TestConnectionFactory(string connectionString):ISqlConnectionFactory{public async Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken=default){var connection=new SqlConnection(connectionString);await connection.OpenAsync(cancellationToken);return connection;}}
}

public sealed class SqlIntegrationFactAttribute:FactAttribute
{
    public SqlIntegrationFactAttribute()
    {
        if(!SqlIntegrationConnection.TryGet(out _))Skip="Configure ConnectionStrings:DefaultConnection in src/Ams.Api/appsettings.json to run SQL integration tests.";
    }
}

internal static class SqlIntegrationConnection
{
    public static string GetRequired()=>TryGet(out var connectionString)?connectionString:throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");

    public static bool TryGet(out string connectionString)
    {
        connectionString=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")??string.Empty;
        if(!string.IsNullOrWhiteSpace(connectionString))return true;

        var path=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","Ams.Api","appsettings.json"));
        if(!File.Exists(path))return false;
        using var document=JsonDocument.Parse(File.ReadAllText(path),new JsonDocumentOptions{CommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true});
        if(!document.RootElement.TryGetProperty("ConnectionStrings",out var connectionStrings)||!connectionStrings.TryGetProperty("DefaultConnection",out var defaultConnection))return false;
        connectionString=defaultConnection.GetString()??string.Empty;
        return !string.IsNullOrWhiteSpace(connectionString);
    }
}
