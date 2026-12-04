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
    public async Task<IReadOnlyList<ChatIntakeOption>> GetOptionsAsync(Guid tenantId, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        return (await c.QueryAsync<ChatIntakeOption>(new CommandDefinition("SELECT OptionGroup,OptionCode,DisplayName FROM Submissions.ChatIntakeOption WHERE (TenantId=@tenantId OR TenantId IS NULL) AND IsActive=1 AND IsDeleted=0 ORDER BY OptionGroup,SortOrder;", new { tenantId }, cancellationToken: ct))).AsList();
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
UPDATE Submissions.ChatIntakeDraft SET DraftJson=@facts,ResolutionJson=@resolution,Version=Version+1,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@OwnerUserId
WHERE TenantId=@TenantId AND OwnerUserId=@OwnerUserId AND ChatIntakeDraftId=@ChatIntakeDraftId AND Version=@expectedVersion AND SubmissionId IS NULL AND IsDeleted=0;
IF @@ROWCOUNT<>1 THROW 51000,'Draft changed. Reload the latest version.',1;
INSERT Submissions.ChatIntakeMessage(TenantId,ChatIntakeDraftId,DraftVersion,RoleCode,Content,CreatedByUserId)
VALUES(@TenantId,@ChatIntakeDraftId,@expectedVersion+1,N'USER',@userMessage,@OwnerUserId),(@TenantId,@ChatIntakeDraftId,@expectedVersion+1,N'ASSISTANT',@assistantMessage,@OwnerUserId);", new { draft.TenantId, draft.OwnerUserId, draft.ChatIntakeDraftId, facts = JsonSerializer.Serialize(draft.Facts, Json), resolution = JsonSerializer.Serialize(draft.Resolution, Json), expectedVersion, userMessage, assistantMessage }, tx, cancellationToken: ct));
        tx.Commit();
    }
    public async Task<ChatIntakeResolution> ResolveAsync(ChatIntakeDraft draft, ChatIntakeDecisions? decisions, CancellationToken ct)
    {
        using var c = await factory.CreateOpenConnectionAsync(ct);
        var f = draft.Facts;
        var r = new ChatIntakeResolution();
        var old = draft.Resolution;
        var accountChoice = decisions is not null ? decisions.AccountId : old.AccountId ?? draft.ContextAccountId;
        r.CreateNewAccount = decisions?.CreateNewAccount ?? old.CreateNewAccount;
        r.CreateNewOpportunity = decisions?.CreateNewOpportunity ?? old.CreateNewOpportunity;
        r.SeparateSubmission = decisions?.SeparateSubmission ?? old.SeparateSubmission;
        var tenantId = draft.TenantId;
        r.Accounts = (await c.QueryAsync<ChatIntakeCandidate>(new CommandDefinition(@"SELECT TOP(20) AccountId Id,AccountName Label,CONCAT(AccountNumber,N' · ',COALESCE(MainEmail,N'')) Detail FROM Client.Account
WHERE TenantId=@tenantId AND IsDeleted=0 AND (AccountId=@accountChoice OR (@name IS NOT NULL AND (AccountName=@name OR AccountNumber=@name OR AccountName LIKE N'%'+@name+N'%'))) ORDER BY CASE WHEN AccountId=@accountChoice THEN 0 WHEN AccountName=@name THEN 1 ELSE 2 END,AccountName;", new { tenantId, accountChoice, name = f.BusinessName }, cancellationToken: ct))).AsList();
        if (r.CreateNewAccount && accountChoice.HasValue) r.Blockers.Add("Choose either an existing account or explicit new-account creation, not both.");
        if (accountChoice.HasValue && !r.Accounts.Any(a => a.Id == accountChoice)) r.Blockers.Add("The selected account is no longer accessible.");
        else if (accountChoice.HasValue) r.AccountId = accountChoice;
        if (!r.AccountId.HasValue && !r.CreateNewAccount) r.Blockers.Add(r.Accounts.Count > 0 ? "Which verified account is the intended named insured? Select an account." : "Resolve the named insured or explicitly approve a new account.");
        if (string.IsNullOrWhiteSpace(f.BusinessName)) r.Blockers.Add("What is the named insured or business name?");
        if (!f.EffectiveDate.HasValue) r.Blockers.Add("What is the effective date, including the year?");
        var options = await GetOptionsAsync(tenantId, ct);
        if (!options.Any(o => o.OptionGroup == "TransactionType" && o.OptionCode == f.TransactionTypeCode)) r.Blockers.Add("Is this new business, renewal, or remarketing?");
        var lobs = (await c.QueryAsync<LobRow>(new CommandDefinition("SELECT LobId,LobCode,LobName FROM Agency.LineOfBusiness WHERE TenantId=@tenantId AND IsActive=1 AND IsDeleted=0 ORDER BY LobName;", new { tenantId }, cancellationToken: ct))).AsList();
        foreach (var name in f.LinesOfBusiness.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var matches = lobs.Where(l => string.Equals(l.LobName, name, StringComparison.OrdinalIgnoreCase) || string.Equals(l.LobCode, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 1) r.LobIds.Add(matches[0].LobId); else r.Blockers.Add($"Clarify coverage '{name}' using an active line of business name or code.");
        }
        if (r.LobIds.Count == 0) r.Blockers.Add("Which line or lines of business are requested? Use an active configured coverage name or code.");
        var accountId = r.AccountId;
        if (accountId.HasValue)
        {
            r.Policies = (await c.QueryAsync<ChatIntakeCandidate>(new CommandDefinition("SELECT TOP(30) PolicyId Id,PolicyNumber Label,CONCAT(LineOfBusiness,N' · ',CONVERT(nvarchar(10),EffectiveDate,23),N' — ',CONVERT(nvarchar(10),ExpirationDate,23),N' · ',Status) Detail FROM Submissions.BoundPolicy WHERE TenantId=@tenantId AND AccountId=@accountId AND IsDeleted=0 AND (@policyNumber IS NULL OR PolicyNumber=@policyNumber) ORDER BY ExpirationDate DESC;", new { tenantId, accountId, policyNumber = f.PolicyNumber }, cancellationToken: ct))).AsList();
            r.PolicyId = decisions is not null ? decisions.PolicyId : old.PolicyId;
            if (r.PolicyId.HasValue && !r.Policies.Any(p => p.Id == r.PolicyId)) { r.Blockers.Add("Selected prior policy does not belong to this account or no longer matches the request."); r.PolicyId = null; }
            if (!r.PolicyId.HasValue && !string.IsNullOrWhiteSpace(f.PolicyNumber) && r.Policies.Count == 1) r.PolicyId = r.Policies[0].Id;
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
        if (!string.IsNullOrWhiteSpace(f.ProducerName)) r.Blockers.Add("Producer assignment must be resolved through the account/opportunity workflow; remove the producer instruction only if no assignment is requested.");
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
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE Submissions.ChatIntakeDraft SET SubmissionId=@submissionId,OpportunityId=@opportunityId,CreationRequestId=@CreationRequestId,ApprovedVersion=@ApprovedVersion,ModifiedDateUtc=SYSUTCDATETIME(),ModifiedByUserId=@OwnerUserId
WHERE TenantId=@TenantId AND OwnerUserId=@OwnerUserId AND ChatIntakeDraftId=@ChatIntakeDraftId AND Version=@ApprovedVersion AND SubmissionId IS NULL AND IsDeleted=0;
IF @@ROWCOUNT<>1 THROW 51000,'Draft approval changed before commit.',1;
INSERT Submissions.ChatIntakeWorkflowOutbox(TenantId,SubmissionId,CreatedByUserId) VALUES(@TenantId,@submissionId,@OwnerUserId);", new { draft.TenantId, draft.OwnerUserId, draft.ChatIntakeDraftId, submissionId, opportunityId, request.CreationRequestId, request.ApprovedVersion }, cancellationToken: ct));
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
    private sealed record LobRow(Guid LobId, string LobCode, string LobName);
}
