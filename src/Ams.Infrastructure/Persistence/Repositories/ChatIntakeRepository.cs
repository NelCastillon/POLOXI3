using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.ChatIntake;
using Ams.Application.Features.DocumentIntake;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class ChatIntakeRepository(ISqlConnectionFactory factory) : IChatIntakeRepository
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public Task<IReadOnlyList<Ams.Application.Features.SubmissionIntake.IntakeCoverageDefinition>> GetCoverageCatalogAsync(Guid tenantId, CancellationToken ct)
        => new IntakeCoverageCatalogRepository(factory).GetAsync(tenantId, ct);
    public async Task<IReadOnlyList<ChatIntakeSchemaField>> GetSubmissionSchemaAsync(CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        const string sql = @"
;WITH Roots AS (
 SELECT OBJECT_ID(N'Submissions.Submission') Id
 UNION SELECT object_id FROM sys.columns WHERE name=N'SubmissionId'
 UNION SELECT c.object_id FROM sys.columns c WHERE c.name=N'RelatedEntityId'
 AND EXISTS(SELECT 1 FROM sys.columns n WHERE n.object_id=c.object_id AND n.name=N'RelatedEntityName')
), Edges AS (
 SELECT parent_object_id SourceId,referenced_object_id TargetId FROM sys.foreign_keys
 UNION SELECT referenced_object_id,parent_object_id FROM sys.foreign_keys
), Related AS (
 SELECT Id FROM Roots
 UNION SELECT e.TargetId FROM Edges e JOIN Roots r ON r.Id=e.SourceId
)
SELECT CONCAT(OBJECT_SCHEMA_NAME(c.object_id),N'.',OBJECT_NAME(c.object_id)) TableName,
 c.name ColumnName,TYPE_NAME(c.user_type_id) DataType,CAST(c.max_length AS int) MaxLength,c.is_nullable IsNullable
FROM sys.columns c JOIN sys.tables t ON t.object_id=c.object_id
WHERE c.object_id IN(SELECT Id FROM Related) AND t.is_ms_shipped=0
ORDER BY TableName,c.column_id;";
        return (await c.QueryAsync<ChatIntakeSchemaField>(new CommandDefinition(sql, cancellationToken: ct))).AsList();
    }
    public async Task<IReadOnlyList<ChatIntakeOption>> GetOptionsAsync(Guid tenantId, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        return (await c.QueryAsync<ChatIntakeOption>(new CommandDefinition(@"SELECT OptionGroup,OptionCode,DisplayName FROM Submissions.ChatIntakeOption WHERE (TenantId=@tenantId OR TenantId IS NULL) AND IsActive=1 AND IsDeleted=0
UNION ALL SELECT N'TaskPriority',PriorityCode,PriorityName FROM Master.TaskPriority;", new { tenantId }, cancellationToken: ct))).AsList();
    }
    public async Task<IReadOnlyList<ChatIntakeDraft>> ListAsync(Guid tenantId, Guid userId, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        return (await c.QueryAsync<ChatIntakeDraft>(new CommandDefinition("SELECT TOP(50) ChatIntakeDraftId,TenantId,OwnerUserId,InputKind,Version,SubmissionId,OpportunityId,CreatedDateUtc FROM Submissions.ChatIntakeDraft WHERE TenantId=@tenantId AND OwnerUserId=@userId AND IsDeleted=0 ORDER BY COALESCE(ModifiedDateUtc,CreatedDateUtc) DESC;", new { tenantId, userId }, cancellationToken: ct))).AsList();
    }
    public async Task<ChatIntakeDraft?> GetAsync(Guid tenantId, Guid userId, Guid id, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        var draft = await c.QuerySingleOrDefaultAsync<ChatIntakeDraft>(new CommandDefinition("SELECT * FROM Submissions.ChatIntakeDraft WHERE TenantId=@tenantId AND OwnerUserId=@userId AND ChatIntakeDraftId=@id AND IsDeleted=0;", new { tenantId, userId, id }, cancellationToken: ct));
        if (draft is null) return null;
        draft.Facts = JsonSerializer.Deserialize<ChatIntakeFacts>(draft.DraftJson, Json) ?? new();
        draft.Resolution = JsonSerializer.Deserialize<ChatIntakeResolution>(draft.ResolutionJson, Json) ?? new();
        draft.Messages = (await c.QueryAsync<ChatIntakeMessage>(new CommandDefinition("SELECT ChatIntakeMessageId,DraftVersion,RoleCode,Content,CreatedDateUtc FROM Submissions.ChatIntakeMessage WHERE TenantId=@tenantId AND ChatIntakeDraftId=@id AND IsDeleted=0 ORDER BY DraftVersion,CASE WHEN RoleCode=N'USER' THEN 0 ELSE 1 END,CreatedDateUtc;", new { tenantId, id }, cancellationToken: ct))).AsList();
        return draft;
    }
    public async Task<Guid> StartAsync(Guid tenantId, Guid userId, ChatIntakeStartRequest request, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        var options = await GetOptionsAsync(tenantId, ct);
        if (!options.Any(o => o.OptionGroup == "InputKind" && o.OptionCode == request.InputKind)) throw new ValidationException("Select an active intake input type.");
        var accountId = request.AccountId;
        if (request.OpportunityId.HasValue)
        {
            var parent = await c.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("SELECT AccountId FROM CRM.Opportunity WHERE TenantId=@tenantId AND OpportunityId=@id AND IsDeleted=0;", new { tenantId, id = request.OpportunityId }, cancellationToken: ct));
            if (!parent.HasValue || (accountId.HasValue && accountId != parent)) throw new InvalidOperationException("Opportunity context is not accessible for this account.");
            accountId = parent;
        }
        if (accountId.HasValue && !await c.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM Client.Account WHERE TenantId=@tenantId AND AccountId=@accountId AND IsDeleted=0) THEN 1 ELSE 0 END AS bit);", new { tenantId, accountId }, cancellationToken: ct)))
            throw new InvalidOperationException("Account context is not accessible.");
        var id = Guid.NewGuid();
        await c.ExecuteAsync(new CommandDefinition("INSERT Submissions.ChatIntakeDraft(ChatIntakeDraftId,TenantId,OwnerUserId,InputKind,ContextAccountId,ContextOpportunityId,CreatedByUserId) VALUES(@id,@tenantId,@userId,@InputKind,@accountId,@OpportunityId,@userId);", new { id, tenantId, userId, request.InputKind, accountId, request.OpportunityId }, cancellationToken: ct));
        return id;
    }
    public async Task<ChatIntakePrompt> GetPromptAsync(Guid tenantId, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        var prompt = await c.QuerySingleOrDefaultAsync<ChatIntakePrompt>(new CommandDefinition("SELECT TOP(1) SystemPrompt,OutputSchemaJson FROM DMS.AiPromptDefinition WHERE (TenantId=@tenantId OR TenantId IS NULL) AND PromptCode=N'CHAT.SUBMISSION.INTAKE' AND StatusCode=N'APPROVED' AND EffectiveFromUtc<=SYSUTCDATETIME() AND (EffectiveToUtc IS NULL OR EffectiveToUtc>SYSUTCDATETIME()) ORDER BY CASE WHEN TenantId=@tenantId THEN 0 ELSE 1 END,EffectiveFromUtc DESC;", new { tenantId }, cancellationToken: ct)) ?? throw new InvalidOperationException("No approved Chat AI Intake prompt is configured.");
        try
        {
            using var schema = JsonDocument.Parse(prompt.OutputSchemaJson);
            if (schema.RootElement.ValueKind != JsonValueKind.Object
                || !schema.RootElement.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "object"
                || !schema.RootElement.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("Chat AI Intake output schema must define an object with properties. Correct the approved prompt configuration.");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("Chat AI Intake output schema is invalid JSON. Correct the approved CHAT.SUBMISSION.INTAKE prompt configuration before retrying. Your saved draft is unchanged.", ex);
        }
        return prompt;
    }
    public async Task SaveAsync(ChatIntakeDraft draft, int expectedVersion, string userMessage, string assistantMessage, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        using var tx = c.BeginTransaction();
        await c.ExecuteAsync(new CommandDefinition(@"
UPDATE Submissions.ChatIntakeDraft SET DraftJson=@facts,ResolutionJson=@resolution,ContextAccountId=@ContextAccountId,ContextOpportunityId=@ContextOpportunityId,Version=Version+1,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@OwnerUserId
WHERE TenantId=@TenantId AND OwnerUserId=@OwnerUserId AND ChatIntakeDraftId=@ChatIntakeDraftId AND Version=@expectedVersion AND SubmissionId IS NULL AND IsDeleted=0;
IF @@ROWCOUNT<>1 THROW 51000,'Draft changed. Reload the latest version.',1;
INSERT Submissions.ChatIntakeMessage(TenantId,ChatIntakeDraftId,DraftVersion,RoleCode,Content,CreatedByUserId)
VALUES(@TenantId,@ChatIntakeDraftId,@expectedVersion+1,N'USER',@userMessage,@OwnerUserId),(@TenantId,@ChatIntakeDraftId,@expectedVersion+1,N'ASSISTANT',@assistantMessage,@OwnerUserId);", new { draft.TenantId, draft.OwnerUserId, draft.ChatIntakeDraftId, draft.ContextAccountId, draft.ContextOpportunityId, facts = JsonSerializer.Serialize(draft.Facts, Json), resolution = JsonSerializer.Serialize(draft.Resolution, Json), expectedVersion, userMessage, assistantMessage }, tx, cancellationToken: ct));
        tx.Commit();
    }
    public async Task<ChatIntakeResolution> ResolveAsync(ChatIntakeDraft draft, ChatIntakeDecisions? decisions, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        var f = draft.Facts;
        var r = new ChatIntakeResolution();
        if (f.FollowUpTasks.Count > 20 || f.DocumentIds.Count > 20 || f.RelationshipRequests.Count > 50)
            r.Blockers.Add("The saved draft exceeds supported linked-record limits. Reduce requests before approval.");
        foreach (var documentId in f.DocumentIds.Distinct())
        {
            var document = await c.QuerySingleOrDefaultAsync<ChatIntakeCandidate>(new CommandDefinition(@"SELECT d.DocumentId Id,d.FileName Label,CONCAT(d.DocumentTypeCode,N' · ',d.StatusCode) Detail
FROM DMS.Document d WITH(UPDLOCK,HOLDLOCK)
WHERE d.TenantId=@tenant AND d.DocumentId=@id AND d.CreatedByUserId=@actor AND d.IsDeleted=0
AND d.EntityId IS NULL AND NULLIF(LTRIM(RTRIM(d.EntityName)),N'') IS NULL
AND EXISTS(SELECT 1 FROM DMS.IntakeMalwareScan scan WITH(UPDLOCK,HOLDLOCK) WHERE scan.TenantId=d.TenantId AND scan.DocumentId=d.DocumentId AND scan.StoragePath=d.StoragePath AND scan.StatusCode=N'CLEAN');",
                new { tenant = draft.TenantId, actor = draft.OwnerUserId, id = documentId }, cancellationToken: ct));
            if (document is null) r.Blockers.Add($"Document {documentId} must be an unlinked document uploaded by you in this tenant with a current CLEAN malware scan. Existing links will not be moved.");
            else r.Documents.Add(document);
        }
        var schema = await GetSubmissionSchemaAsync(ct);
        foreach (var related in f.RelationshipRequests)
        {
            var errors = new List<ValidationResult>();
            Validator.TryValidateObject(related, new ValidationContext(related), errors, true);
            r.Blockers.AddRange(errors.Select(error => $"Related record request: {error.ErrorMessage}"));
            var tableFields = schema.Where(field => string.Equals(field.TableName, related.TableName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (tableFields.Count == 0) r.Blockers.Add($"Related table '{related.TableName}' is not in the verified submission relationship catalog.");
            else
            {
                foreach (var value in related.Values ?? [])
                    if (!tableFields.Any(field => string.Equals(field.ColumnName, value.Key, StringComparison.OrdinalIgnoreCase)))
                        r.Blockers.Add($"'{related.TableName}.{value.Key}' is not a verified database field.");
                r.Blockers.Add($"Requested {related.Action} on {related.TableName}: {related.Instruction}. This related action requires its authorized workflow handler; it will not be saved as notes or executed by intake creation.");
            }
        }
        if (f.ExpirationDate.HasValue && (!f.EffectiveDate.HasValue || f.ExpirationDate <= f.EffectiveDate))
            r.Blockers.Add("Submission expiration must be after the explicitly supplied effective date.");
        if (!string.IsNullOrWhiteSpace(f.PriorityCode) && !await c.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM Submissions.SubmissionReferenceOption WHERE TenantId=@TenantId AND OptionGroup=N'SubmissionPriority' AND OptionCode=@code AND IsActive=1 AND IsDeleted=0) THEN 1 ELSE 0 END AS bit);", new { draft.TenantId, code = f.PriorityCode }, cancellationToken: ct)))
            r.Blockers.Add("Choose an active configured submission priority code.");
        var old = draft.Resolution;
        var accountChoice = decisions is not null ? decisions.AccountId : old.AccountId ?? draft.ContextAccountId;
        r.CreateNewAccount = decisions?.CreateNewAccount ?? old.CreateNewAccount;
        r.CreateNewOpportunity = decisions?.CreateNewOpportunity ?? old.CreateNewOpportunity;
        r.SeparateSubmission = decisions?.SeparateSubmission ?? old.SeparateSubmission;
        var tenantId = draft.TenantId;
        r.Accounts = (await c.QueryAsync<ChatIntakeCandidate>(new CommandDefinition(@"SELECT TOP(20) AccountId Id,AccountName Label,CONCAT(AccountNumber,N' · ',COALESCE(MainEmail,N'')) Detail FROM Client.Account
WHERE TenantId=@tenantId AND IsDeleted=0 AND (AccountId=@accountChoice OR AccountNumber=@number OR (@name IS NOT NULL AND (AccountName=@name OR AccountNumber=@name OR AccountName LIKE N'%'+@name+N'%'))) ORDER BY CASE WHEN AccountId=@accountChoice THEN 0 WHEN AccountName=@name THEN 1 ELSE 2 END,AccountName;", new { tenantId, accountChoice, number = f.AccountNumber, name = f.BusinessName }, cancellationToken: ct))).AsList();
        if (!string.IsNullOrWhiteSpace(f.AccountNumber))
        {
            var exact = (await c.QueryAsync<ChatIntakeCandidate>(new CommandDefinition("SELECT AccountId Id,AccountName Label,AccountNumber Detail FROM Client.Account WHERE TenantId=@tenantId AND AccountNumber=@number AND IsDeleted=0;", new { tenantId, number = f.AccountNumber }, cancellationToken: ct))).AsList();
            if (exact.Count != 1) r.Blockers.Add("The supplied account number does not identify one accessible account. Correct it before continuing.");
            else if (!string.Equals(exact[0].Label.Trim(), f.BusinessName?.Trim(), StringComparison.OrdinalIgnoreCase)) r.Blockers.Add("The account number and named insured do not match. Confirm the intended account and business name.");
            else if (accountChoice.HasValue && accountChoice != exact[0].Id) r.Blockers.Add("The selected account differs from the supplied account number. Resolve the conflict.");
            else if (decisions is null && !r.CreateNewAccount) accountChoice = exact[0].Id;
            if (r.CreateNewAccount) r.Blockers.Add("A supplied existing account number cannot be used to create a new account. Clarify the intended insured.");
        }
        if (r.CreateNewAccount && accountChoice.HasValue) r.Blockers.Add("Choose either an existing account or explicit new-account creation, not both.");
        if (accountChoice.HasValue && !r.Accounts.Any(a => a.Id == accountChoice)) r.Blockers.Add("The selected account is no longer accessible.");
        else if (accountChoice.HasValue) r.AccountId = accountChoice;
        if (r.AccountId.HasValue && !string.IsNullOrWhiteSpace(f.BusinessName)
            && !string.Equals(r.Accounts.First(a => a.Id == r.AccountId).Label.Trim(), f.BusinessName.Trim(), StringComparison.OrdinalIgnoreCase))
            r.Blockers.Add("The selected account name differs from the named insured. Correct or confirm the business name before continuing.");
        if (!r.AccountId.HasValue && !r.CreateNewAccount) r.Blockers.Add(r.Accounts.Count > 0 ? "Which verified account is the intended named insured? Select an account." : "Resolve the named insured or explicitly approve a new account.");
        if (string.IsNullOrWhiteSpace(f.BusinessName)) r.Blockers.Add("What is the named insured or business name?");
        if (!f.EffectiveDate.HasValue) r.Blockers.Add("What is the effective date, including the year?");
        var options = await GetOptionsAsync(tenantId, ct);
        if (!options.Any(o => o.OptionGroup == "TransactionType" && o.OptionCode == f.TransactionTypeCode)) r.Blockers.Add("Is this new business, renewal, or remarketing?");
        var lobs = (await c.QueryAsync<LobRow>(new CommandDefinition("SELECT LobId,LobCode,LobName FROM Agency.LineOfBusiness WHERE TenantId=@tenantId AND IsActive=1 AND IsDeleted=0 ORDER BY LobName;", new { tenantId }, cancellationToken: ct))).AsList();
        foreach (var name in f.LinesOfBusiness.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var matches = lobs.Where(l => string.Equals(l.LobName, name, StringComparison.OrdinalIgnoreCase) || string.Equals(l.LobCode, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 1)
            {
                if (!r.LobIds.Contains(matches[0].LobId)) { r.LobIds.Add(matches[0].LobId); r.CanonicalLobNames.Add(matches[0].LobName); }
            }
            else r.Blockers.Add($"Clarify coverage '{name}' using an active line of business name or code.");
        }
        if (r.LobIds.Count == 0) r.Blockers.Add("Which line or lines of business are requested? Use an active configured coverage name or code.");
        r.CoverageCatalog = (await GetCoverageCatalogAsync(tenantId, ct)).ToList();
        var coverageLines = new HashSet<(Guid, Guid?)>();
        foreach (var requirement in f.CoverageRequirements)
        {
            var results = new List<System.ComponentModel.DataAnnotations.ValidationResult>();
            if (!System.ComponentModel.DataAnnotations.Validator.TryValidateObject(requirement, new(requirement), results, true))
                r.Blockers.AddRange(results.Select(result => result.ErrorMessage ?? "Invalid requested coverage."));
            var matches = lobs.Where(l => string.Equals(l.LobName, requirement.LineOfBusiness, StringComparison.OrdinalIgnoreCase) || string.Equals(l.LobCode, requirement.LineOfBusiness, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1 || !r.LobIds.Contains(matches[0].LobId))
                r.Blockers.Add($"Requested coverage '{requirement.LineOfBusiness}' must match a selected active line of business.");
            else
            {
                requirement.LineOfBusiness = matches[0].LobName;
                if (!coverageLines.Add((matches[0].LobId, requirement.IntakeCoverageDefinitionId))) r.Blockers.Add("Combine requested terms into one requirement per configured coverage and line.");
                try { Ams.Application.Features.SubmissionIntake.IntakeCoverageValidator.Validate(requirement, matches[0].LobId, r.CoverageCatalog); }
                catch (System.ComponentModel.DataAnnotations.ValidationException ex) { r.Blockers.Add(ex.Message); }
            }
        }
        var accountId = r.AccountId;
        if (accountId.HasValue)
        {
            r.Policies = (await c.QueryAsync<ChatIntakeCandidate>(new CommandDefinition("SELECT TOP(30) PolicyId Id,PolicyNumber Label,CONCAT(LineOfBusiness,N' · ',CONVERT(nvarchar(10),EffectiveDate,23),N' — ',CONVERT(nvarchar(10),ExpirationDate,23),N' · ',Status) Detail FROM Submissions.BoundPolicy WHERE TenantId=@tenantId AND AccountId=@accountId AND IsDeleted=0 AND (@policyNumber IS NULL OR PolicyNumber=@policyNumber) ORDER BY ExpirationDate DESC;", new { tenantId, accountId, policyNumber = f.PolicyNumber }, cancellationToken: ct))).AsList();
            r.PolicyId = decisions is not null ? decisions.PolicyId : old.PolicyId;
            if (r.PolicyId.HasValue && !r.Policies.Any(p => p.Id == r.PolicyId)) { r.Blockers.Add("Selected prior policy does not belong to this account or no longer matches the request."); r.PolicyId = null; }
            if (!r.PolicyId.HasValue && !string.IsNullOrWhiteSpace(f.PolicyNumber) && r.Policies.Count == 1) r.PolicyId = r.Policies[0].Id;
            r.VerifiedPolicyNumber = r.Policies.FirstOrDefault(p => p.Id == r.PolicyId)?.Label;
            if ((f.TransactionTypeCode is "RENEWAL" or "REMARKETING" || !string.IsNullOrWhiteSpace(f.PolicyNumber)) && !r.PolicyId.HasValue) r.Blockers.Add("Select the prior policy that applies to this request.");
            r.Opportunities = (await c.QueryAsync<ChatIntakeCandidate>(new CommandDefinition(@"SELECT TOP(30) o.OpportunityId Id,o.OpportunityName Label,CONCAT(o.OpportunityNumber,N' · ',COALESCE(s.StageName,o.StageName),N' · ',CONVERT(nvarchar(10),o.CloseDate,23)) Detail
FROM CRM.Opportunity o JOIN CRM.OpportunityStage s ON s.TenantId=o.TenantId AND s.OpportunityStageId=o.OpportunityStageId AND s.IsActive=1 AND s.IsClosedStage=0
WHERE o.TenantId=@tenantId AND o.AccountId=@accountId AND o.IsDeleted=0
AND EXISTS(SELECT 1 FROM CRM.OpportunityLine l WHERE l.TenantId=o.TenantId AND l.OpportunityId=o.OpportunityId AND l.IsDeleted=0 AND l.LobId IN @lobIds AND CAST(l.TargetEffectiveDate AS date)=CAST(@effective AS date))
ORDER BY o.CreatedDateUtc DESC;", new { tenantId, accountId, lobIds = r.LobIds.Count > 0 ? r.LobIds : [Guid.Empty], effective = f.EffectiveDate }, cancellationToken: ct))).AsList();
            var opportunityChoice = decisions is not null ? decisions.OpportunityId : old.OpportunityId ?? draft.ContextOpportunityId;
            if (opportunityChoice.HasValue && r.Opportunities.Any(o => o.Id == opportunityChoice)) r.OpportunityId = opportunityChoice;
            else if (opportunityChoice.HasValue) r.Blockers.Add("Selected opportunity is not open or does not match the requested account, coverage and term.");
            if (r.CreateNewOpportunity && r.OpportunityId.HasValue) r.Blockers.Add("Choose either a new opportunity or reuse an existing opportunity, not both.");
            if (!r.OpportunityId.HasValue && !r.CreateNewOpportunity) r.Blockers.Add(r.Opportunities.Count > 0 ? "Select the eligible opportunity to reuse, or explicitly approve a separate new opportunity." : "Approve creation of a new opportunity for this request.");
            if (r.OpportunityId.HasValue)
            {
                var actualLines = (await c.QueryAsync<Guid>(new CommandDefinition("SELECT LobId FROM CRM.OpportunityLine WHERE TenantId=@tenantId AND OpportunityId=@id AND IsDeleted=0 AND LobId IS NOT NULL;", new { tenantId, id = r.OpportunityId }, cancellationToken: ct))).ToHashSet();
                if (!actualLines.SetEquals(r.LobIds)) r.Blockers.Add("The existing opportunity coverage lines differ from this preview. Resolve coverage differences before reusing it.");
            }
            r.Duplicates = (await c.QueryAsync<ChatIntakeCandidate>(new CommandDefinition("SELECT TOP(20) SubmissionId Id,SubmissionNumber Label,CONCAT(NamedInsured,N' · ',Status,N' · ',CONVERT(nvarchar(10),EffectiveDate,23)) Detail FROM Submissions.Submission WHERE TenantId=@tenantId AND AccountId=@accountId AND CAST(EffectiveDate AS date)=CAST(@effective AS date) AND IsDeleted=0 ORDER BY CreatedDateUtc DESC;", new { tenantId, accountId, effective = f.EffectiveDate }, cancellationToken: ct))).AsList();
            if (r.Duplicates.Count > 0 && !r.SeparateSubmission) r.Blockers.Add("A submission already exists for this account and effective date. Open it or explicitly confirm a separate submission.");
        }
        else if (!r.CreateNewOpportunity) r.Blockers.Add("Approve a new opportunity for the new account.");
        if (f.NewContact is { } contact)
        {
            var errors = new List<ValidationResult>();
            Validator.TryValidateObject(contact, new ValidationContext(contact), errors, true);
            r.Blockers.AddRange(errors.Select(error => $"New contact: {error.ErrorMessage}"));
            var types = (await c.QueryAsync<(string TypeCode, string TypeName)>(new CommandDefinition("SELECT TypeCode,TypeName FROM Client.ContactType WHERE TenantId=@tenantId AND IsDefault=1 AND IsActive=1 AND IsDeleted=0;", new { tenantId }, cancellationToken: ct))).ToList();
            if (types.Count != 1) r.Blockers.Add("Configure exactly one active default contact type before creating this contact.");
            else { r.ContactTypeCode = types[0].TypeCode; r.ContactTypeName = types[0].TypeName; }
            var statuses = (await c.QueryAsync<(int Id, string Code)>(new CommandDefinition("SELECT s.StatusCodeId Id,s.StatusCode Code FROM Master.StatusCode s JOIN Master.StatusCategory cat ON cat.StatusCategoryId=s.StatusCategoryId WHERE cat.CategoryCode=N'GENERAL' AND s.StatusCode=N'ACTIVE' AND s.IsActive=1;", cancellationToken: ct))).ToList();
            if (statuses.Count != 1) r.Blockers.Add("Configure an active general contact status before creating this contact.");
            else { r.ContactStatusCodeId = statuses[0].Id; r.ContactStatusCode = statuses[0].Code; }
            if (accountId.HasValue && await c.ExecuteScalarAsync<bool>(new CommandDefinition(@"SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM Client.Contact WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@tenantId AND AccountId=@accountId AND IsDeleted=0 AND ((FirstName=@first AND LastName=@last) OR (@email IS NOT NULL AND Email=@email))) THEN 1 ELSE 0 END AS bit);", new { tenantId, accountId, first = contact.FirstName?.Trim(), last = contact.LastName?.Trim(), email = string.IsNullOrWhiteSpace(contact.Email) ? null : contact.Email.Trim() }, cancellationToken: ct)))
                r.Blockers.Add("This account already has a matching contact name or email. Review that contact; clarify or withdraw the new-contact request before creation.");
        }
        foreach (var assignment in new[] { (Name: f.ProducerName, Role: "Producer"), (Name: f.CsrName, Role: "CSR") })
        {
            if (string.IsNullOrWhiteSpace(assignment.Name)) continue;
            var candidates = (await c.QueryAsync<ChatIntakeCandidate>(new CommandDefinition(@"SELECT u.UserId Id,COALESCE(u.FullName,CONCAT(u.FirstName,N' ',u.LastName)) Label,u.Email Detail
FROM IAM.[User] u WHERE u.TenantId=@tenant AND u.IsActive=1 AND u.IsDeleted=0 AND u.StatusCode=N'Active'
AND (u.FullName=@name OR CONCAT(u.FirstName,N' ',u.LastName)=@name OR u.Email=@name OR u.UserName=@name)
AND EXISTS(SELECT 1 FROM IAM.UserRole ur JOIN IAM.Role role ON role.RoleId=ur.RoleId AND role.TenantId=@tenant AND role.IsActive=1 AND role.IsDeleted=0
WHERE ur.UserId=u.UserId AND ur.TenantId=@tenant AND ur.IsActive=1 AND ur.IsDeleted=0
AND (ur.EffectiveStartDateUtc IS NULL OR ur.EffectiveStartDateUtc<=SYSUTCDATETIME()) AND (ur.EffectiveEndDateUtc IS NULL OR ur.EffectiveEndDateUtc>SYSUTCDATETIME())
AND (role.RoleCode=@role OR role.RoleName=@role));", new { tenant = draft.TenantId, name = assignment.Name.Trim(), role = assignment.Role }, cancellationToken: ct))).AsList();
            if (assignment.Role == "Producer") { r.Producers = candidates; if (candidates.Count == 1) r.ProducerUserId = candidates[0].Id; }
            else { r.Csrs = candidates; if (candidates.Count == 1) r.CsrUserId = candidates[0].Id; }
            if (candidates.Count != 1) r.Blockers.Add($"Clarify the {assignment.Role} using an exact unique active tenant user name or email with that role.");
        }
        foreach (var task in f.FollowUpTasks)
        {
            var errors = new List<ValidationResult>();
            Validator.TryValidateObject(task, new ValidationContext(task), errors, true);
            r.Blockers.AddRange(errors.Select(error => $"Follow-up task: {error.ErrorMessage}"));
            if (!await c.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM Master.TaskPriority WHERE PriorityCode=@code) THEN 1 ELSE 0 END AS bit);", new { code = task.PriorityCode }, cancellationToken: ct)))
                r.Blockers.Add($"Follow-up task '{task.Title}' requires a configured task priority code.");
            if (task.AssignedToUserId.HasValue && !await c.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM IAM.[User] WHERE UserId=@id AND TenantId=@tenant AND IsActive=1 AND IsDeleted=0 AND StatusCode=N'Active') THEN 1 ELSE 0 END AS bit);", new { id = task.AssignedToUserId, tenant = draft.TenantId }, cancellationToken: ct)))
                r.Blockers.Add($"Follow-up task '{task.Title}' assignee is not an active tenant user.");
        }
        r.Blockers.AddRange(f.UnresolvedInstructions.Select(i => $"Unresolved instruction: {i}"));
        if (!await c.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM Submissions.SubmissionReferenceOption WHERE TenantId=@tenantId AND OptionGroup=N'RiskState' AND OptionCode=@state AND IsActive=1 AND IsDeleted=0) THEN 1 ELSE 0 END AS bit);", new { tenantId, state = f.State }, cancellationToken: ct)))
            r.Blockers.Add("Provide an active configured risk state; chat does not assume one.");
        var requiredFields = await new DocumentIntakeRepository(factory).GetRequiredFieldsSettingAsync(tenantId, ct);
        var values = new Dictionary<string, string?>
        {
            ["source"] = "ChatAI", ["businessName"] = f.BusinessName,
            ["lineOfBusiness"] = f.LinesOfBusiness.FirstOrDefault(), ["email"] = f.Email, ["phone"] = f.Phone,
            ["state"] = f.State, ["existingPolicyNumber"] = f.PolicyNumber, ["notes"] = f.Notes,
            ["requestedEffectiveDate"] = f.EffectiveDate?.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ["estimatedPremium"] = f.EstimatedPremium?.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        var fields = values.Select(value => new DocumentIntakeDraftFieldDto(Guid.Empty, "SUBMISSION", "submission",
            "submission." + value.Key, value.Value, value.Value, value.Value, "TEXT", null, null, null, null, null,
            "UNMAPPED", DocumentIntakeReviewStatuses.Approved, [])).ToArray();
        r.Blockers.AddRange(DocumentIntakePromotionRequirements.Evaluate(fields, requiredFields));
        return r;
    }
    public async Task AcquireCreationLockAsync(Guid tenantId, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        await c.ExecuteAsync(new CommandDefinition(@"
IF @@TRANCOUNT=0 THROW 51000,'Chat creation requires an active transaction.',1;
DECLARE @result int;
EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=0;
IF @result<0 THROW 51000,'Another chat submission is being created. Retry after it completes and review any duplicate warnings.',1;",
            new { resource = $"ChatIntakeCreation:{tenantId:D}" }, cancellationToken: ct));
    }
    public async Task CompleteAsync(ChatIntakeDraft draft, ChatIntakeCreateRequest request, Guid submissionId, Guid opportunityId, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE Submissions.ChatIntakeDraft SET SubmissionId=@submissionId,OpportunityId=@opportunityId,ResolutionJson=@resolutionJson,CreationRequestId=@CreationRequestId,ApprovedVersion=@ApprovedVersion,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@OwnerUserId
WHERE TenantId=@TenantId AND OwnerUserId=@OwnerUserId AND ChatIntakeDraftId=@ChatIntakeDraftId AND Version=@ApprovedVersion AND SubmissionId IS NULL AND IsDeleted=0;
IF @@ROWCOUNT<>1 THROW 51000,'Draft approval changed before commit.',1;
INSERT Submissions.ChatIntakeWorkflowOutbox(TenantId,SubmissionId,CreatedByUserId) VALUES(@TenantId,@submissionId,@OwnerUserId);", new { draft.TenantId, draft.OwnerUserId, draft.ChatIntakeDraftId, submissionId, opportunityId, resolutionJson = JsonSerializer.Serialize(draft.Resolution, Json), request.CreationRequestId, request.ApprovedVersion }, cancellationToken: ct));
    }
    public async Task<IReadOnlyList<ChatWorkflowDispatch>> GetPendingWorkflowAsync(CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        return (await c.QueryAsync<ChatWorkflowDispatch>(new CommandDefinition("SELECT TOP(10) TenantId,SubmissionId,CreatedByUserId ActorUserId FROM Submissions.ChatIntakeWorkflowOutbox WHERE WorkflowInstanceId IS NULL AND IsDeleted=0 AND NextAttemptDateUtc<=SYSUTCDATETIME() ORDER BY CreatedDateUtc;", cancellationToken: ct))).AsList();
    }
    public async Task<bool> IsWorkflowStartedAsync(ChatWorkflowDispatch dispatch, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        return await c.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM Workflow.WorkflowInstance WITH(UPDLOCK,HOLDLOCK) WHERE TenantId=@TenantId AND TargetEntityId=@SubmissionId AND TargetEntityName=N'Submission' AND IsDeleted=0) THEN 1 ELSE 0 END AS bit);", dispatch, cancellationToken: ct));
    }
    public async Task MarkWorkflowStartedAsync(ChatWorkflowDispatch dispatch, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        await c.ExecuteAsync(new CommandDefinition("UPDATE Submissions.ChatIntakeWorkflowOutbox SET WorkflowInstanceId=(SELECT TOP(1) WorkflowInstanceId FROM Workflow.WorkflowInstance WHERE TenantId=@TenantId AND TargetEntityId=@SubmissionId AND TargetEntityName=N'Submission' AND IsDeleted=0 ORDER BY CreatedDateUtc),LastError=NULL,ModifiedDateUtc=SYSUTCDATETIME() WHERE TenantId=@TenantId AND SubmissionId=@SubmissionId;", dispatch, cancellationToken: ct));
    }
    public async Task FailWorkflowAsync(ChatWorkflowDispatch dispatch, string error, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        await c.ExecuteAsync(new CommandDefinition("UPDATE Submissions.ChatIntakeWorkflowOutbox SET AttemptCount=AttemptCount+1,LastError=@error,NextAttemptDateUtc=DATEADD(minute,5,SYSUTCDATETIME()),ModifiedDateUtc=SYSUTCDATETIME() WHERE TenantId=@TenantId AND SubmissionId=@SubmissionId AND WorkflowInstanceId IS NULL;", new { dispatch.TenantId, dispatch.SubmissionId, error = error[..Math.Min(error.Length, 2000)] }, cancellationToken: ct));
    }
    public async Task LinkDocumentsAsync(ChatIntakeDraft draft, Guid submissionId, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        foreach (var documentId in draft.Facts.DocumentIds.Distinct())
        {
            await c.ExecuteAsync(new CommandDefinition(@"
IF @@TRANCOUNT=0 THROW 51000,'Document linking requires the submission transaction.',1;
IF NOT EXISTS(SELECT 1 FROM Submissions.Submission WHERE TenantId=@tenant AND SubmissionId=@submission AND IsDeleted=0)
 THROW 51000,'Submission is not accessible for document linking.',1;
UPDATE d SET EntityName=N'Submission',EntityId=@submission,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@actor
FROM DMS.Document d WHERE d.TenantId=@tenant AND d.DocumentId=@id AND d.CreatedByUserId=@actor AND d.IsDeleted=0
AND d.EntityId IS NULL AND NULLIF(LTRIM(RTRIM(d.EntityName)),N'') IS NULL
AND EXISTS(SELECT 1 FROM DMS.IntakeMalwareScan scan WHERE scan.TenantId=d.TenantId AND scan.DocumentId=d.DocumentId AND scan.StoragePath=d.StoragePath AND scan.StatusCode=N'CLEAN');
IF @@ROWCOUNT<>1 THROW 51000,'Document eligibility changed; no existing document link will be moved.',1;",
                new { tenant = draft.TenantId, actor = draft.OwnerUserId, id = documentId, submission = submissionId }, cancellationToken: ct));
            await new DocumentRepository(factory).LogAccessAsync(draft.TenantId, documentId, draft.OwnerUserId, null, "LINK", null, ct);
        }
    }
    private sealed record LobRow(Guid LobId, string LobCode, string LobName);
}
