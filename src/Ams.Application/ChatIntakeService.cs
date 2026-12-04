using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Ams.Application.Abstractions.Intelligence;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.ChatIntake;
using Ams.Application.Features.Intelligence;
using Ams.Application.Features.SubmissionIntake;

namespace Ams.Application;

public sealed class ChatIntakeService(IChatIntakeRepository repository, IAiProviderRouter ai, IIntelligenceService intelligence,
    ISubmissionIntakeService intake, IDocumentIntakeRepository documents, IPromotionTransaction transaction,
    IWorkflowService workflows) : IChatIntakeService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public Task<IReadOnlyList<ChatIntakeOption>> GetOptionsAsync(Guid tenantId, CancellationToken ct = default) => repository.GetOptionsAsync(tenantId, ct);
    public Task<IReadOnlyList<ChatIntakeDraft>> ListAsync(Guid tenantId, Guid userId, CancellationToken ct = default) => repository.ListAsync(tenantId, userId, ct);
    public Task<ChatIntakeDraft?> GetAsync(Guid tenantId, Guid userId, Guid id, CancellationToken ct = default) => repository.GetAsync(tenantId, userId, id, ct);
    public async Task<ChatIntakeDraft> StartAsync(Guid tenantId, Guid userId, ChatIntakeStartRequest request, CancellationToken ct = default)
    {
        Validate(request);
        var id = await repository.StartAsync(tenantId, userId, request, ct);
        return await RequiredAsync(tenantId, userId, id, ct);
    }
    public async Task<ChatIntakeDraft> AnalyzeAsync(Guid tenantId, Guid userId, Guid id, ChatIntakeAnalyzeRequest request, CancellationToken ct = default)
    {
        Validate(request);
        var draft = await RequiredAsync(tenantId, userId, id, ct);
        EnsureEditable(draft, request.ExpectedVersion);
        var prompt = await repository.GetPromptAsync(tenantId, ct);
        var input = JsonSerializer.Serialize(new { currentDraft = draft.Facts, inputKind = draft.InputKind, messages = draft.Messages.Where(m => m.RoleCode == "USER").Select(m => m.Content), newMessage = request.Message }, Json);
        var generated = await ai.GenerateAsync(tenantId, "CHAT.SUBMISSION.INTAKE", prompt.SystemPrompt, input, prompt.OutputSchemaJson,
            id.ToString("N"), new AiExecutionContext("Submission", "ChatIntakeDraft", id, $"Submissions.ChatIntakeDraft/{id}", "CHAT", id, "Conversation", "CHAT.SUBMISSION.INTAKE"), cancellationToken: ct);
        var facts = JsonSerializer.Deserialize<ChatIntakeFacts>(generated.StructuredOutputJson ?? generated.Content, Json)
            ?? throw new InvalidOperationException("AI returned no structured draft. Your saved conversation is unchanged.");
        facts.LinesOfBusiness ??= [];
        facts.UnresolvedInstructions ??= [];
        facts.Provenance ??= [];
        Validate(facts);
        if (facts.LinesOfBusiness.Count > 20 || facts.Provenance.Count > 100 || facts.UnresolvedInstructions.Count > 50)
            throw new InvalidOperationException("The intake exceeds the supported draft size. Split the request into smaller intakes.");
        var identityChanged = !string.Equals(draft.Facts.BusinessName, facts.BusinessName, StringComparison.OrdinalIgnoreCase)
            || draft.Facts.EffectiveDate != facts.EffectiveDate || draft.Facts.TransactionTypeCode != facts.TransactionTypeCode
            || !draft.Facts.LinesOfBusiness.SequenceEqual(facts.LinesOfBusiness, StringComparer.OrdinalIgnoreCase);
        if (identityChanged) draft.Resolution = new();
        draft.Facts = facts;
        draft.Resolution = await repository.ResolveAsync(draft, null, ct);
        if (draft.Resolution.Accounts.Count > 1 || draft.Resolution.Opportunities.Count > 1 || draft.Resolution.Policies.Count > 1)
        {
            try
            {
                var question = JsonSerializer.Serialize(new { facts.BusinessName, facts.TransactionTypeCode, facts.EffectiveDate, draft.Resolution.Accounts, draft.Resolution.Opportunities, draft.Resolution.Policies }, Json);
                var result = await intelligence.SearchWithPoloxiAsync(new PoloxiSearchRequest(tenantId, userId, question[..Math.Min(question.Length, 3900)], 5, id.ToString("N")), ct);
                draft.Resolution.AmbiguityExplanation = result.GroundedExplanation;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                draft.Resolution.AmbiguityExplanation = "POLOXI analysis is unavailable. Select the intended record from the verified candidates; no records have been created.";
            }
        }
        await repository.SaveAsync(draft, request.ExpectedVersion, request.Message, Summary(draft), ct);
        return await RequiredAsync(tenantId, userId, id, ct);
    }
    public async Task<ChatIntakeDraft> UpdateAsync(Guid tenantId, Guid userId, Guid id, ChatIntakeDecisions request, CancellationToken ct = default)
    {
        Validate(request);
        var draft = await RequiredAsync(tenantId, userId, id, ct);
        EnsureEditable(draft, request.ExpectedVersion);
        draft.Resolution = await repository.ResolveAsync(draft, request, ct);
        await repository.SaveAsync(draft, request.ExpectedVersion, "Updated account, policy and opportunity decisions.", Summary(draft), ct);
        return await RequiredAsync(tenantId, userId, id, ct);
    }
    public Task<ChatIntakeCreated> CreateAsync(Guid tenantId, Guid userId, Guid id, ChatIntakeCreateRequest request, CancellationToken ct = default)
    {
        Validate(request);
        if (request.CreationRequestId == Guid.Empty) throw new ValidationException("A stable creation request ID is required.");
        return transaction.ExecuteAsync(tenantId, id, async () =>
        {
            await repository.AcquireCreationLockAsync(tenantId, ct);
            var draft = await RequiredAsync(tenantId, userId, id, ct);
            if (draft.SubmissionId is Guid existing)
            {
                if (draft.ApprovedVersion != request.ApprovedVersion || draft.CreationRequestId != request.CreationRequestId)
                    throw new InvalidOperationException("This draft was already created from a different approval. Open its existing submission.");
                return new ChatIntakeCreated(existing, draft.OpportunityId!.Value, true);
            }
            EnsureEditable(draft, request.ApprovedVersion);
            var saved = draft.Resolution;
            var decisions = new ChatIntakeDecisions(saved.AccountId, saved.OpportunityId, saved.PolicyId, saved.CreateNewAccount, saved.CreateNewOpportunity, saved.SeparateSubmission, draft.Version);
            var fresh = await repository.ResolveAsync(draft, decisions, ct);
            if (!fresh.CanCreate) throw new InvalidOperationException(string.Join(" ", fresh.Blockers));
            if (saved.AccountId != fresh.AccountId || saved.OpportunityId != fresh.OpportunityId || saved.PolicyId != fresh.PolicyId || !saved.LobIds.SequenceEqual(fresh.LobIds))
                throw new InvalidOperationException("The proposed links changed. Refresh and approve the updated preview.");
            var config = await documents.GetPromotionConfigurationAsync(tenantId, "SUBMISSION", ct)
                ?? throw new InvalidOperationException("Submission intake promotion configuration is not active.");
            var facts = draft.Facts;
            var capture = new CreateSubmissionIntakeRequest
            {
                TenantId = tenantId, Source = "ChatAI", BusinessName = facts.BusinessName!, LineOfBusiness = facts.LinesOfBusiness.First(),
                Email = facts.Email, Phone = facts.Phone, State = facts.State, RequestedEffectiveDate = facts.EffectiveDate,
                ExistingPolicyNumber = facts.PolicyNumber, EstimatedPremium = facts.EstimatedPremium,
                RawPayload = JsonSerializer.Serialize(new { draft.Facts, resolution = fresh, draft.InputKind, draft.Version }, Json),
                Notes = facts.Notes, CreatedByUserId = userId, SourceIdempotencyKey = $"CHAT-INTAKE:{id:D}:{request.ApprovedVersion}"
            };
            Validate(capture);
            var intakeId = await intake.CaptureAsync(capture, ct);
            var result = await intake.PromoteAsync(intakeId, new PromoteSubmissionIntakeRequest
            {
                TenantId = tenantId, AccountId = fresh.AccountId, CreateNewAccount = fresh.CreateNewAccount,
                ExistingOpportunityId = fresh.OpportunityId, LobId = fresh.LobIds.First(), AdditionalLobIds = fresh.LobIds.Skip(1).ToList(),
                OpportunityLinePriorityCode = config.OpportunityLinePriorityCode, OpportunityLineStatusCode = config.OpportunityLineStatusCode,
                OpportunityCloseDays = config.OpportunityCloseDays, OpportunityWinProbability = config.OpportunityWinProbability,
                SubmissionTermMonths = config.SubmissionTermMonths, ProcessedByUserId = userId
            }, ct);
            await repository.CompleteAsync(draft, request, result.SubmissionId, result.OpportunityId, ct);
            return new ChatIntakeCreated(result.SubmissionId, result.OpportunityId, false);
        }, ct);
    }
    public async Task DispatchWorkflowsAsync(CancellationToken ct = default)
    {
        foreach (var dispatch in await repository.GetPendingWorkflowAsync(ct))
        {
            try
            {
                await transaction.ExecuteAsync(dispatch.TenantId, dispatch.SubmissionId, async () =>
                {
                    if (!await repository.IsWorkflowStartedAsync(dispatch, ct))
                        await workflows.InitiateAsync(dispatch.TenantId, "Submission", dispatch.SubmissionId, null, dispatch.ActorUserId, "Started from approved Chat AI Intake.", ct);
                    await repository.MarkWorkflowStartedAsync(dispatch, ct);
                    return true;
                }, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { await repository.FailWorkflowAsync(dispatch, ex.Message, ct); }
        }
    }
    private async Task<ChatIntakeDraft> RequiredAsync(Guid tenantId, Guid userId, Guid id, CancellationToken ct)
        => await repository.GetAsync(tenantId, userId, id, ct) ?? throw new InvalidOperationException("Chat intake was not found or is not accessible to this user.");
    private static void EnsureEditable(ChatIntakeDraft draft, int version)
    {
        if (draft.SubmissionId.HasValue) throw new InvalidOperationException("This draft already created a submission. Open the existing record.");
        if (draft.Version != version) throw new InvalidOperationException("This draft changed. Reload the latest version before continuing.");
    }
    private static void Validate(object value) => Validator.ValidateObject(value, new ValidationContext(value), true);
    private static string Summary(ChatIntakeDraft draft) => draft.Resolution.CanCreate
        ? "Your draft is ready for preview approval. Review the insured, effective date, coverage lines and record links, then select Create submission. No records have been created."
        : "Before creating this submission: " + string.Join(" ", draft.Resolution.Blockers);
}
