using System.ComponentModel.DataAnnotations;
using Ams.Application.Common.Validation;
using System.Text.Json;
using Ams.Application.Abstractions.Intelligence;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.ChatIntake;
using Ams.Application.Features.Contacts;
using Ams.Application.Features.Intelligence;
using Ams.Application.Features.SubmissionIntake;
using Ams.Application.Features.Submissions;

namespace Ams.Application;

public sealed class ChatIntakeService(IChatIntakeRepository repository, IAiProviderRouter ai, IIntelligenceService intelligence,
    ISubmissionIntakeService intake, IDocumentIntakeRepository documents, IPromotionTransaction transaction,
    IWorkflowService workflows, IContactRepository contacts, IChatIntakeKnowledgeAdvisor knowledge,
    ISubmissionService submissions, IAiModelSetupRepository modelSetup, IAiProviderRouteRepository routes) : IChatIntakeService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public Task<IReadOnlyList<ChatIntakeOption>> GetOptionsAsync(Guid tenantId, CancellationToken ct = default) => repository.GetOptionsAsync(tenantId, ct);
    public Task<IReadOnlyList<ChatIntakeModelOption>> GetModelsAsync(Guid tenantId, CancellationToken ct = default) => modelSetup.GetChatModelsAsync(tenantId, ct);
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
        if (request.ModelDeploymentId.HasValue && !(await GetModelsAsync(tenantId, ct)).Any(m => m.ModelDeploymentId == request.ModelDeploymentId.Value))
            throw new ValidationException("The selected model is unavailable for this tenant and chat feature. Refresh the model list.");
        var prompt = await repository.GetPromptAsync(tenantId, ct);
        var schema = await repository.GetSubmissionSchemaAsync(ct);
        var options = await repository.GetOptionsAsync(tenantId, ct);
        var safety = await routes.GetSafetyPolicyAsync(tenantId, ct);
        var input = ChatIntakePromptBuilder.Build(draft.Facts, draft.InputKind, request.Message, schema, options,
            draft.Messages.Where(m => m.RoleCode == "USER").Select(m => m.Content), safety.MaximumInputCharacters, prompt.SystemPrompt.Length,
            await repository.GetCoverageCatalogAsync(tenantId, ct));
        var generated = await ai.GenerateAsync(tenantId, "CHAT.SUBMISSION.INTAKE", prompt.SystemPrompt, input, prompt.OutputSchemaJson,
            id.ToString("N"), new AiExecutionContext("Submission", "ChatIntakeDraft", id, $"Submissions.ChatIntakeDraft/{id}", "CHAT", id, "Conversation", "CHAT.SUBMISSION.INTAKE") { ModelDeploymentId = request.ModelDeploymentId }, cancellationToken: ct);
        var facts = JsonSerializer.Deserialize<ChatIntakeFacts>(generated.StructuredOutputJson ?? generated.Content, Json)
            ?? throw new InvalidOperationException("AI returned no structured draft. Your saved conversation is unchanged.");
        facts.LinesOfBusiness ??= [];
        facts.CoverageRequirements ??= [];
        facts.UnresolvedInstructions ??= [];
        facts.Provenance ??= [];
        facts.RelationshipRequests ??= [];
        facts.FollowUpTasks ??= [];
        facts.DocumentIds ??= [];
        facts.Email = ContactValueFormatter.Email(facts.Email);
        facts.Phone = ContactValueFormatter.Phone(facts.Phone);
        Validate(facts);
        foreach (var requirement in facts.CoverageRequirements) Validate(requirement);
        if (facts.CoverageRequirements.Count > 100) throw new ValidationException("At most 100 configured coverage requirements are supported.");
        if (facts.LinesOfBusiness.Count > 20 || facts.Provenance.Count > 100 || facts.UnresolvedInstructions.Count > 50 || facts.RelationshipRequests.Count > 50 || facts.FollowUpTasks.Count > 20 || facts.DocumentIds.Count > 20)
            throw new InvalidOperationException("The intake exceeds the supported draft size. Split the request into smaller intakes.");
        var insuredChanged = !string.Equals(draft.Facts.BusinessName, facts.BusinessName, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(draft.Facts.AccountNumber, facts.AccountNumber, StringComparison.OrdinalIgnoreCase);
        var identityChanged = insuredChanged
            || draft.Facts.EffectiveDate != facts.EffectiveDate || draft.Facts.TransactionTypeCode != facts.TransactionTypeCode
            || draft.Facts.PolicyNumber != facts.PolicyNumber
            || !draft.Facts.LinesOfBusiness.SequenceEqual(facts.LinesOfBusiness, StringComparer.OrdinalIgnoreCase);
        if (identityChanged && draft.Version > 0)
        {
            draft.Resolution = new();
            draft.ContextOpportunityId = null;
            if (insuredChanged) draft.ContextAccountId = null;
        }
        draft.Facts = facts;
        ChatIntakeReviewUpdater.ApplyChatChoices(draft);
        draft.Resolution = await repository.ResolveAsync(draft, null, ct);
        await AddKnowledgeAdviceAsync(draft, ct);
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
        ChatIntakeReviewUpdater.Apply(draft, request);
        Validate(draft.Facts);
        draft.Resolution = await repository.ResolveAsync(draft, request, ct);
        await AddKnowledgeAdviceAsync(draft, ct);
        await repository.SaveAsync(draft, request.ExpectedVersion, "Updated account, policy and opportunity decisions.", Summary(draft), ct);
        return await RequiredAsync(tenantId, userId, id, ct);
    }
    private async Task AddKnowledgeAdviceAsync(ChatIntakeDraft draft, CancellationToken ct)
    {
        try
        {
            draft.Resolution.KnowledgeAdvice = (await knowledge.GetAdviceAsync(draft.TenantId, draft.Facts, ct)).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            draft.Resolution.KnowledgeWarning = $"Knowledge advice is unavailable: {ex.Message}. Operational validation is unchanged.";
        }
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
            var requestedDefinitions = draft.Facts.CoverageRequirements.Select(r => r.IntakeCoverageDefinitionId).ToHashSet();
            if (JsonSerializer.Serialize(saved.CoverageCatalog.Where(d => requestedDefinitions.Contains(d.IntakeCoverageDefinitionId)), Json)
                != JsonSerializer.Serialize(fresh.CoverageCatalog.Where(d => requestedDefinitions.Contains(d.IntakeCoverageDefinitionId)), Json))
                throw new InvalidOperationException("Coverage configuration changed. Refresh and approve the updated preview.");
            if (saved.AccountId != fresh.AccountId || saved.OpportunityId != fresh.OpportunityId || saved.PolicyId != fresh.PolicyId || !saved.LobIds.SequenceEqual(fresh.LobIds))
                throw new InvalidOperationException("The proposed links changed. Refresh and approve the updated preview.");
            if (saved.ProducerUserId != fresh.ProducerUserId || saved.CsrUserId != fresh.CsrUserId)
                throw new InvalidOperationException("The proposed assignments changed. Refresh and approve the updated preview.");
            if (!saved.Documents.SequenceEqual(fresh.Documents))
                throw new InvalidOperationException("The proposed documents changed. Refresh and approve the updated preview.");
            if (draft.Facts.NewContact is not null && (saved.ContactTypeCode != fresh.ContactTypeCode || saved.ContactStatusCodeId != fresh.ContactStatusCodeId || saved.ContactStatusCode != fresh.ContactStatusCode))
                throw new InvalidOperationException("Contact configuration changed. Refresh and approve the updated preview.");
            var config = await documents.GetPromotionConfigurationAsync(tenantId, "SUBMISSION", ct)
                ?? throw new InvalidOperationException("Submission intake promotion configuration is not active.");
            var facts = draft.Facts;
            var capture = new CreateSubmissionIntakeRequest
            {
                TenantId = tenantId, Source = "ChatAI", BusinessName = facts.BusinessName!, LineOfBusiness = fresh.CanonicalLobNames.First(),
                Email = facts.Email, Phone = facts.Phone, State = facts.State, RequestedEffectiveDate = facts.EffectiveDate,
                ExistingPolicyNumber = fresh.VerifiedPolicyNumber ?? facts.PolicyNumber, EstimatedPremium = facts.EstimatedPremium,
                RawPayload = JsonSerializer.Serialize(new { draft.Facts, resolution = fresh, draft.InputKind, draft.Version }, Json),
                Notes = facts.Notes, AssignedToUserId = fresh.ProducerUserId, CreatedByUserId = userId, SourceIdempotencyKey = $"CHAT-INTAKE:{id:D}:{request.ApprovedVersion}"
            };
            Validate(capture);
            var intakeId = await intake.CaptureAsync(capture, ct);
            var result = await intake.PromoteAsync(intakeId, new PromoteSubmissionIntakeRequest
            {
                TenantId = tenantId, AccountId = fresh.AccountId, CreateNewAccount = fresh.CreateNewAccount,
                ExistingOpportunityId = fresh.OpportunityId, LobId = fresh.LobIds.First(), AdditionalLobIds = fresh.LobIds.Skip(1).ToList(),
                OpportunityName = facts.OpportunityName,
                CoverageRequirements = facts.CoverageRequirements.Select(requirement =>
                {
                    var index = fresh.CanonicalLobNames.FindIndex(name => string.Equals(name, requirement.LineOfBusiness, StringComparison.OrdinalIgnoreCase));
                    if (index < 0) throw new ValidationException("Requested coverage must match a selected canonical line of business.");
                    Validate(requirement);
                    return new SubmissionLineCoverageRequirementRequest
                    {
                        LobId = fresh.LobIds[index], OccurrenceLimit = requirement.OccurrenceLimit, AggregateLimit = requirement.AggregateLimit,
                        IntakeCoverageDefinitionId = requirement.IntakeCoverageDefinitionId, Fields = requirement.Fields,
                        Sublimit = requirement.Sublimit, Deductible = requirement.Deductible, Retention = requirement.Retention,
                        CoveredOperations = requirement.CoveredOperations, FormsAndEndorsements = requirement.FormsAndEndorsements,
                        Exclusions = requirement.Exclusions, Conditions = requirement.Conditions, SourceQuote = requirement.SourceQuote
                    };
                }).ToList(),
                OpportunityLinePriorityCode = config.OpportunityLinePriorityCode, OpportunityLineStatusCode = config.OpportunityLineStatusCode,
                OpportunityCloseDays = config.OpportunityCloseDays, OpportunityWinProbability = config.OpportunityWinProbability,
                SubmissionTermMonths = config.SubmissionTermMonths, ProcessedByUserId = userId,
                SubmissionPriorityCode = facts.PriorityCode, SubmissionDescription = facts.Description,
                SubmissionExpirationDate = facts.ExpirationDate, SubmissionIsRush = facts.IsRush,
                SubmissionProducerUserId = fresh.ProducerUserId, SubmissionCsrUserId = fresh.CsrUserId
            }, ct);
            if (facts.NewContact is { } contact)
            {
                var contactRequest = new CreateContactRequest
                {
                    TenantId = tenantId, AccountId = result.AccountId,
                    FirstName = contact.FirstName!.Trim(), LastName = contact.LastName!.Trim(),
                    Email = contact.Email, Phone = contact.Phone, JobTitle = contact.JobTitle,
                    ContactTypeCode = fresh.ContactTypeCode!, StatusCode = fresh.ContactStatusCode!,
                    StatusCodeId = fresh.ContactStatusCodeId!.Value, CreatedByUserId = userId
                };
                Validate(contactRequest);
                fresh.CreatedContactId = await contacts.CreateAsync(contactRequest, ct);
            }
            draft.Resolution = fresh;
            foreach (var task in facts.FollowUpTasks)
            {
                var taskRequest = new CreateSubmissionFollowUpTaskRequest(tenantId, task.Title, task.Description,
                    task.PriorityCode, task.AssignedToUserId, task.DueDate, userId);
                Validate(taskRequest);
                fresh.CreatedTaskIds.Add(await submissions.CreateFollowUpTaskAsync(result.SubmissionId, taskRequest, ct));
            }
            await repository.CompleteAsync(draft, request, result.SubmissionId, result.OpportunityId, ct);
            await repository.LinkDocumentsAsync(draft, result.SubmissionId, ct);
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
