using System.Text.Json;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.DocumentIntake;
using Ams.Application.Features.Submissions;
using Ams.Application.Features.SubmissionIntake;

namespace Ams.Application;

public sealed class DocumentIntakeService : IDocumentIntakeService
{
    private readonly IDocumentIntakeRepository _repository;
    private readonly ISubmissionIntakeService _submissionIntakeService;
    private readonly IDocumentIntakeOperationsRepository _operations;
    private readonly ILineOfBusinessRepository _lineOfBusinessRepository;
    private readonly ISubmissionService _submissionService;
    private readonly ISubmissionReferenceOptionRepository _referenceOptions;
    private readonly IPromotionTransaction _promotionTransaction;

    public DocumentIntakeService(IDocumentIntakeRepository repository, ISubmissionIntakeService submissionIntakeService, IDocumentIntakeOperationsRepository operations, ILineOfBusinessRepository lineOfBusinessRepository, ISubmissionService submissionService, ISubmissionReferenceOptionRepository referenceOptions, IPromotionTransaction promotionTransaction)
    {
        _repository = repository;
        _submissionIntakeService = submissionIntakeService;
        _operations = operations;
        _lineOfBusinessRepository = lineOfBusinessRepository;
        _submissionService = submissionService;
        _referenceOptions = referenceOptions;
        _promotionTransaction = promotionTransaction;
    }

    public Task<PagedResult<DocumentIntakeSessionDto>> SearchAsync(Guid tenantId, string? searchTerm, string? moduleCode, string? statusCode, Guid? assignedToUserId, Guid? targetEntityId = null, int pageNumber = 1, int pageSize = 50, CancellationToken cancellationToken = default)
        => _repository.SearchAsync(tenantId, searchTerm, moduleCode, statusCode, assignedToUserId, targetEntityId, pageNumber, pageSize, cancellationToken);

    public Task<IReadOnlyCollection<DocumentIntakeDocumentStatusDto>> GetDocumentStatusesAsync(Guid tenantId, string moduleCode, Guid targetEntityId, CancellationToken cancellationToken = default)
    {
        if (!DocumentIntakeModules.All.Contains(moduleCode))
            throw new System.ComponentModel.DataAnnotations.ValidationException("A supported document intake module is required.");
        if (targetEntityId == Guid.Empty)
            throw new System.ComponentModel.DataAnnotations.ValidationException("A target entity is required.");
        return _repository.GetDocumentStatusesAsync(tenantId, moduleCode, targetEntityId, cancellationToken);
    }

    public async Task<DocumentIntakeDetailDto?> GetAsync(Guid tenantId, Guid intakeSessionId, CancellationToken cancellationToken = default)
    {
        var detail = await _repository.GetAsync(tenantId, intakeSessionId, cancellationToken);
        if (detail is null || !string.Equals(detail.Session.ModuleCode, DocumentIntakeModules.Submission, StringComparison.OrdinalIgnoreCase))
        {
            return detail;
        }

        var readiness = await GetPromotionReadinessAsync(detail, cancellationToken);
        return detail with { PromotionReadiness = readiness };
    }

    public Task<Guid> CreateAsync(CreateDocumentIntakeSessionCommand command, CancellationToken cancellationToken = default)
    {
        DocumentIntakeValidator.Validate(command);
        return _repository.CreateSessionAsync(command, cancellationToken);
    }

    public Task AttachDocumentAsync(AttachDocumentToIntakeCommand command, CancellationToken cancellationToken = default)
    {
        DocumentIntakeValidator.Validate(command);
        return _repository.AttachDocumentAsync(command, cancellationToken);
    }

    public async Task QueueAsync(QueueDocumentIntakeCommand command, CancellationToken cancellationToken = default)
    {
        DocumentIntakeValidator.Validate(command);
        var settings=await _operations.GetSettingsAsync(command.TenantId,cancellationToken);
        if(settings.MalwareEnabled)await _operations.EnsureDocumentCleanAsync(command.TenantId,command.IntakeSessionId,false,cancellationToken);
        await _repository.QueueAsync(command, cancellationToken);
    }

    public Task ReviewFieldAsync(ReviewDocumentIntakeFieldCommand command, CancellationToken cancellationToken = default)
    {
        DocumentIntakeValidator.Validate(command);
        return _repository.ReviewFieldAsync(command, cancellationToken);
    }

    public async Task ResolveIssueAsync(ResolveDocumentIntakeIssueCommand command, CancellationToken cancellationToken = default)
    {
        DocumentIntakeValidator.Validate(command);
        var detail = await _repository.GetAsync(command.TenantId, command.IntakeSessionId, cancellationToken)
            ?? throw new InvalidOperationException("Intake session was not found.");
        var issue = detail.Issues.SingleOrDefault(x => x.IntakeIssueId == command.IntakeIssueId)
            ?? throw new InvalidOperationException("Intake issue was not found.");
        var field = command.IntakeDraftFieldId.HasValue
            ? detail.DraftFields.SingleOrDefault(x => x.IntakeDraftFieldId == command.IntakeDraftFieldId && x.FieldPath == issue.FieldPath)
                ?? throw new InvalidOperationException("The selected field does not belong to this issue.")
            : null;
        if (command.ResolutionCode != "OPEN" && issue.FieldPath == "submission.lineOfBusiness")
        {
            var value = command.ReviewedValue ?? field?.ReviewedValue ?? detail.DraftFields.FirstOrDefault(x => x.FieldPath == issue.FieldPath)?.ReviewedValue;
            var matches = string.IsNullOrWhiteSpace(value) ? [] : await _lineOfBusinessRepository.FindExactAsync(command.TenantId, value, cancellationToken);
            if (matches.Count(x => x.IsActive) != 1)
                throw new InvalidOperationException("Select one active canonical Line of Business before revalidation.");
        }
        await _repository.ResolveIssueAsync(command with
        {
            ResolutionNotes = string.IsNullOrWhiteSpace(command.ResolutionNotes)
                ? command.ResolutionCode == "OPEN" ? "Issue reopened by reviewer; reviewed data retained." : "Reviewed correction saved and validation requested."
                : command.ResolutionNotes
        }, cancellationToken);
    }

    public async Task ReprocessAsync(ReprocessDocumentIntakeCommand command, CancellationToken cancellationToken = default)
    {
        DocumentIntakeValidator.Validate(command);
        await _promotionTransaction.ExecuteAsync(command.TenantId, command.IntakeSessionId, async () =>
        {
            var promotion = await _repository.GetPromotionAsync(command.TenantId, command.IntakeSessionId, string.Empty, cancellationToken);
            if (promotion is not null) throw new InvalidOperationException("An official or partially committed promotion exists. Reconcile or open that promotion rather than reprocessing its evidence.");
            await _repository.ReprocessAsync(command, cancellationToken);
            return true;
        }, cancellationToken);
    }

    public Task CancelAsync(CancelDocumentIntakeCommand command, CancellationToken cancellationToken = default)
    {
        DocumentIntakeValidator.Validate(command);
        return _repository.CancelAsync(command, cancellationToken);
    }

    public async Task<DocumentIntakePromotionResult> PromoteAsync(PromoteDocumentIntakeCommand command, CancellationToken cancellationToken = default)
    {
        DocumentIntakeValidator.Validate(command);
        var progress = new PromotionProgress(_repository, command);
        var started = false;
        DocumentIntakePromotionResult? committed = null;
        try
        {
            var result = await _promotionTransaction.ExecuteAsync(command.TenantId, command.IntakeSessionId, async () =>
            {
                await _repository.StartLivePromotionProgressAsync(command, cancellationToken);
                started = true;
                return await PromoteCoreAsync(command, progress, cancellationToken);
            }, cancellationToken);
            committed = result;
            await _repository.SetLivePromotionProgressAsync(command, 6, "COMPLETED", result.Message, result.TargetEntityId, CancellationToken.None);
            return result;
        }
        catch (Exception ex)
        {
            if (committed is not null) return committed;
            var message = ex is InvalidOperationException or System.ComponentModel.DataAnnotations.ValidationException
                ? ex.Message : "Promotion failed during this stage. No success was confirmed. Check the API logs for the underlying error.";
            if (started) await _repository.SetLivePromotionProgressAsync(command, progress.Stage, "FAILED", message, null, CancellationToken.None);
            throw;
        }
    }

    public Task<DocumentIntakePromotionProgressDto> GetPromotionProgressAsync(Guid tenantId, Guid intakeSessionId, CancellationToken cancellationToken = default)
        => _repository.GetLivePromotionProgressAsync(tenantId, intakeSessionId, cancellationToken);

    private sealed class PromotionProgress(IDocumentIntakeRepository repository, PromoteDocumentIntakeCommand command) : ISubmissionPromotionProgress
    {
        public int Stage { get; private set; } = 1;
        public async Task ReportAsync(int stage, CancellationToken cancellationToken)
        {
            Stage = stage;
            await repository.SetLivePromotionProgressAsync(command, stage, "PROCESSING", null, null, cancellationToken);
        }
    }

    private async Task<DocumentIntakePromotionResult> PromoteCoreAsync(PromoteDocumentIntakeCommand command, PromotionProgress progress, CancellationToken cancellationToken)
    {
        var existing = await _repository.GetPromotionAsync(command.TenantId, command.IntakeSessionId, command.IdempotencyKey, cancellationToken);
        if (existing?.TargetEntityId is Guid existingTarget)
            return new(command.IntakeSessionId, existingTarget, DocumentIntakeModules.Submission, true, "The reviewed intake was already promoted.");
        var detail = await GetAsync(command.TenantId, command.IntakeSessionId, cancellationToken)
            ?? throw new InvalidOperationException("Document intake session was not found for the current tenant.");
        if (!string.Equals(detail.Session.ModuleCode, DocumentIntakeModules.Submission, StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"Promotion for module '{detail.Session.ModuleCode}' is not available. Reviewed draft data remains preserved.");
        if (detail.PromotionReadiness is not { CanPromote: true } readiness)
            throw new InvalidOperationException($"Document intake cannot be promoted: {string.Join("; ", detail.PromotionReadiness?.Blockers ?? ["Promotion readiness could not be determined."])}");

        var draft = await _repository.BuildReviewedSubmissionDraftAsync(command.TenantId, command.IntakeSessionId, cancellationToken);
        var configuration = await _repository.GetPromotionConfigurationAsync(command.TenantId, detail.Session.ModuleCode, cancellationToken)
            ?? throw new InvalidOperationException("Submission promotion configuration is not active for this tenant.");
        var requestJson = JsonSerializer.Serialize(draft);
        if (existing is not null && !await _repository.CanRecoverStagingOnlyPromotionAsync(command.TenantId, command.IntakeSessionId, existing.IntakePromotionId, requestJson, cancellationToken))
            throw new InvalidOperationException("This legacy promotion could not be verified as an unchanged staging-only failure. Automatic retry is blocked to prevent duplicate records. An administrator must reconcile its saved Account, Opportunity and Submission links before recovery.");
        var promotionStart = existing is null
            ? await _repository.BeginPromotionAsync(command, requestJson, cancellationToken)
            : new DocumentIntakePromotionStart(existing.IntakePromotionId, false);
        var promotionId = promotionStart.IntakePromotionId;
        if (!promotionStart.Created && existing is null)
        {
            existing = await _repository.GetPromotionAsync(command.TenantId, command.IntakeSessionId, command.IdempotencyKey, cancellationToken);
        }
        if (!promotionStart.Created && existing?.TargetEntityId is Guid concurrentTarget)
            return new(command.IntakeSessionId, concurrentTarget, DocumentIntakeModules.Submission, true, "The reviewed intake was already promoted.");
        if (!promotionStart.Created && existing?.SubmissionIntakeId is null)
            throw new InvalidOperationException("Promotion for this intake session is already in progress.");

        var submissionIntakeId = existing?.SubmissionIntakeId ?? await _submissionIntakeService.CaptureAsync(new CreateSubmissionIntakeRequest
        {
            TenantId = command.TenantId,
            Source = draft.Source,
            ApplicantName = draft.ApplicantName,
            BusinessName = draft.BusinessName,
            Fein = draft.Fein,
            Email = draft.Email,
            Phone = draft.Phone,
            AddressLine = draft.AddressLine,
            City = draft.City,
            State = draft.State,
            PostalCode = draft.PostalCode,
            ExistingPolicyNumber = draft.ExistingPolicyNumber,
            ProducerCode = draft.ProducerCode,
            LineOfBusiness = draft.LineOfBusiness,
            RequestedEffectiveDate = draft.RequestedEffectiveDate,
            EstimatedPremium = draft.EstimatedPremium,
            Attachments = string.Join(',', detail.Documents.Select(document => document.DocumentId)),
            RawPayload = requestJson,
            Notes = draft.Notes,
            AssignedToUserId = detail.Session.AssignedToUserId,
            CreatedByUserId = command.ActorUserId
            ,SourceIdempotencyKey = $"AI-DOCUMENT-INTAKE:{command.IntakeSessionId:D}:SUBMISSION"
        }, cancellationToken);
        await _repository.UpdatePromotionProgressAsync(command.TenantId, promotionId, submissionIntakeId, existing?.AccountId, existing?.OpportunityId, readiness.LobId, null, cancellationToken);

        PromoteSubmissionIntakeResult promoted;
        try
        {
            promoted = await _submissionIntakeService.PromoteWithProgressAsync(submissionIntakeId, new PromoteSubmissionIntakeRequest
            {
                TenantId = command.TenantId,
                AccountId = command.ExistingAccountId ?? existing?.AccountId,
                CreateNewAccount = command.CreateNewAccount,
                LobId = readiness.LobId!.Value,
                OpportunityLinePriorityCode = configuration.OpportunityLinePriorityCode,
                OpportunityLineStatusCode = configuration.OpportunityLineStatusCode,
                OpportunityCloseDays = configuration.OpportunityCloseDays,
                OpportunityWinProbability = configuration.OpportunityWinProbability,
                SubmissionTermMonths = configuration.SubmissionTermMonths,
                ProcessedByUserId = command.ActorUserId
            }, progress, cancellationToken);
        }
        catch (Exception ex)
        {
            await _repository.UpdatePromotionProgressAsync(command.TenantId, promotionId, submissionIntakeId, existing?.AccountId, existing?.OpportunityId, readiness.LobId, ex.Message, cancellationToken);
            throw;
        }

        await _repository.UpdatePromotionProgressAsync(command.TenantId, promotionId, submissionIntakeId, promoted.AccountId, promoted.OpportunityId, readiness.LobId, null, cancellationToken);

        await progress.ReportAsync(5, cancellationToken);
        if (configuration.LinkSourceDocuments)
        {
            await _repository.LinkDocumentsToSubmissionAsync(command.TenantId, command.IntakeSessionId, promotionId, promoted.SubmissionId, command.ActorUserId, cancellationToken);
        }

        if (configuration.CreateFollowUpTask)
        {
            await _submissionService.CreateFollowUpTaskAsync(promoted.SubmissionId, new CreateSubmissionFollowUpTaskRequest(
                command.TenantId,
                configuration.FollowUpTaskTitle ?? throw new InvalidOperationException("Configured intake follow-up task title is required."),
                configuration.FollowUpTaskDescription,
                configuration.FollowUpTaskPriorityCode,
                detail.Session.AssignedToUserId,
                configuration.FollowUpDueDays.HasValue ? DateOnly.FromDateTime(DateTime.UtcNow.AddDays(configuration.FollowUpDueDays.Value)) : null,
                command.ActorUserId), cancellationToken);
        }

        await _submissionService.AddNoteAsync(promoted.SubmissionId, new AddSubmissionNoteRequest(
            command.TenantId,
            $"Created from governed Document Intake session {detail.Session.SessionNumber}. {detail.Documents.Count} source document(s) linked.",
            command.ActorUserId), cancellationToken);

        await progress.ReportAsync(6, cancellationToken);
        var resultJson = JsonSerializer.Serialize(promoted);
        await _repository.CompletePromotionAsync(command.TenantId, command.IntakeSessionId, promotionId, promoted.SubmissionId, resultJson, command.ActorUserId, command.RowVersion, cancellationToken);
        return new(command.IntakeSessionId, promoted.SubmissionId, DocumentIntakeModules.Submission, false, promoted.Message);
    }

    private async Task<DocumentIntakePromotionReadinessDto> GetPromotionReadinessAsync(DocumentIntakeDetailDto detail, CancellationToken cancellationToken)
    {
        var blockers = new List<string>();
        var configuration = await _repository.GetPromotionConfigurationAsync(detail.Session.TenantId, detail.Session.ModuleCode, cancellationToken);
        if (configuration is null)
        {
            blockers.Add("Submission promotion configuration is not active for this tenant.");
        }
        else if (configuration.RequireReadyStatus && !string.Equals(detail.Session.StatusCode, DocumentIntakeStatuses.Ready, StringComparison.OrdinalIgnoreCase))
        {
            blockers.Add("The intake must complete review and reach READY status.");
        }

        if (detail.Issues.Any(issue => issue.SeverityCode == "ERROR" && issue.StatusCode == "OPEN"))
        {
            blockers.Add("All blocking intake errors must be resolved.");
        }

        if (detail.Documents.Count == 0)
        {
            blockers.Add("At least one source document is required.");
        }

        var requiredFields = await _repository.GetRequiredFieldsSettingAsync(detail.Session.TenantId, cancellationToken);
        blockers.AddRange(DocumentIntakePromotionRequirements.Evaluate(detail.DraftFields, requiredFields));

        var options = await _referenceOptions.GetAllAsync(detail.Session.TenantId, cancellationToken: cancellationToken);
        if (!options.Any(option => option.OptionGroup == "SubmissionPriority" && option.IsActive && option.IsDefault))
        {
            blockers.Add("A default submission priority must be configured before promotion.");
        }
        var stateField = detail.DraftFields.FirstOrDefault(field => string.Equals(field.FieldPath, "submission.state", StringComparison.OrdinalIgnoreCase));
        var stateReviewed = stateField?.ReviewStatusCode is DocumentIntakeReviewStatuses.Approved or DocumentIntakeReviewStatuses.Corrected;
        var state = stateReviewed ? stateField?.ReviewedValue ?? stateField?.NormalizedValue ?? stateField?.ExtractedValue : null;
        if (!options.Any(option => option.OptionGroup == "RiskState" && option.IsActive
            && (string.Equals(option.OptionCode, state, StringComparison.OrdinalIgnoreCase) || option.IsDefault)))
        {
            blockers.Add("A valid reviewed risk state or an active default risk state must be configured before promotion.");
        }
        if (configuration is not null)
        {
            if (string.IsNullOrWhiteSpace(configuration.OpportunityLinePriorityCode)) blockers.Add("Opportunity line priority must be configured before promotion.");
            if (string.IsNullOrWhiteSpace(configuration.OpportunityLineStatusCode)) blockers.Add("Opportunity line status must be configured before promotion.");
            if (configuration.SubmissionTermMonths is < 1 or > 120) blockers.Add("Submission term must be configured between 1 and 120 months before promotion.");
        }

        LineOfBusinessDto? lob = null;
        var lobField = detail.DraftFields.FirstOrDefault(field => string.Equals(field.FieldPath, "submission.lineOfBusiness", StringComparison.OrdinalIgnoreCase));
        var lobReviewed = lobField?.ReviewStatusCode is DocumentIntakeReviewStatuses.Approved or DocumentIntakeReviewStatuses.Corrected;
        var lobValue = lobReviewed ? lobField?.ReviewedValue ?? lobField?.NormalizedValue ?? lobField?.ExtractedValue : null;
        if (!string.IsNullOrWhiteSpace(lobValue))
        {
            var matches = await _lineOfBusinessRepository.FindExactAsync(detail.Session.TenantId, lobValue, cancellationToken);
            if (matches.Count == 1)
            {
                lob = matches[0];
            }
            else
            {
                blockers.Add(matches.Count == 0
                    ? $"Line of business '{lobValue}' does not match an active tenant configuration record."
                    : $"Line of business '{lobValue}' matches multiple active tenant records and must be corrected.");
            }
        }

        return new(blockers.Count == 0, lob?.LobId, lob?.LobCode, lob?.LobName, blockers);
    }
}
