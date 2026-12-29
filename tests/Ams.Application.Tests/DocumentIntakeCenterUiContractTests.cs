using Xunit;

namespace Ams.Application.Tests;

public sealed class DocumentIntakeCenterUiContractTests
{
    [Fact]
    public void ProcessingProgressUsesPersistedScheduledWorkNotSimulatedPercentages()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var page = File.ReadAllText(Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "DocumentIntake", "DocumentIntakeDetail.razor"));
        Assert.Contains("<progress class=\"di-work-progress\" max=\"@_detail.WorkItems.Count\" value=\"@CompletedWorkCount\"", page);
        Assert.Contains("_detail.WorkItems.GroupBy(x => x.WorkTypeCode)", page);
        Assert.Contains("stage.Select(x => x.StatusCode.Replace('_', ' ')).Distinct()", page);
        Assert.Contains("Scheduled work progress", page);
        Assert.Contains("Additional stages may be scheduled", page);
    }

    [Fact]
    public void LiveStatusIsDistinctAndShowsPersistedSyncAndReviewActions()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var folder = Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "DocumentIntake");
        var page = File.ReadAllText(Path.Combine(folder, "DocumentIntakeDetail.razor"));
        var css = File.ReadAllText(Path.Combine(folder, "DocumentIntakeDetail.razor.css"));
        Assert.Contains("di-live-workflow @WorkflowTone", page);
        Assert.Contains("di-workflow-tile @WorkflowTone", page);
        Assert.Contains("_lastStatusRefresh = DateTimeOffset.UtcNow", page);
        Assert.Contains("AUTO-REFRESH · every 3 seconds", page);
        Assert.Contains("LIVE UPDATE INTERRUPTED", page);
        Assert.Contains("ShouldRefreshStatus", page);
        Assert.Contains("x.StatusCode == DocumentIntakeWorkStatuses.Processing", page);
        Assert.Contains("href=\"#di-reviewed-fields\"", page);
        Assert.Contains("href=\"#di-intake-issues\"", page);
        Assert.Contains("di-tone-review", css);
        Assert.Contains("di-tone-success", css);
        Assert.Contains("prefers-reduced-motion", css);
        Assert.Contains("var(--um-surface)", css);
    }

    [Fact]
    public void ManualCreationOpensModuleConfiguredUploadStep()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var folder = Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "DocumentIntake");
        var center = File.ReadAllText(Path.Combine(folder, "DocumentIntakeCenter.razor"));
        var detail = File.ReadAllText(Path.Combine(folder, "DocumentIntakeDetail.razor"));
        Assert.Contains("?upload=true", center);
        Assert.Contains("SupplyParameterFromQuery(Name = \"upload\")", detail);
        Assert.Contains("OpenUploadOnCreate", detail);
        Assert.Contains("_detail.Documents.Count == 0", detail);
        Assert.Contains("SearchDocumentGroupsAsync(_tenantId", detail);
        Assert.Contains("SearchDocumentConfigItemsAsync(_tenantId, \"DocumentCategory\"", detail);
        Assert.Contains("DefaultDocumentTypeCode=\"@_uploadDocumentTypeCode\"", detail);
        Assert.Contains("DefaultCategoryCode=\"@_uploadCategoryCode\"", detail);
        Assert.DoesNotContain("DefaultDocumentTypeCode=\"General\"", detail);
        Assert.DoesNotContain("DefaultCategoryCode=\"Other\"", detail);
    }

    [Fact]
    public void ProcessingShowsAcceptancePersistedStatusAndNextSteps()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var page = File.ReadAllText(Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "DocumentIntake", "DocumentIntakeDetail.razor"));
        Assert.Contains("class=\"di-processing-status\" role=\"status\" aria-live=\"polite\"", page);
        Assert.Contains("Refresh status", page);
        Assert.Contains("Processing request accepted", page);
        Assert.Contains("Reprocessing request accepted", page);
        Assert.Contains("Documents queued — waiting for a worker", page);
        Assert.Contains("Processing finished — review required", page);
        Assert.Contains("Processing needs attention", page);
        Assert.Contains("PollProcessingAsync(_processingPolling.Token)", page);
        Assert.Contains("GetDocumentIntakeAsync(Id, cancellationToken)", page);
        Assert.Contains("_processingPolling.Cancel()", page);
        Assert.Contains("Processing may still be running", page);
        Assert.Contains("_detail.WorkItems.Count(x => x.StatusCode == DocumentIntakeWorkStatuses.Completed)", page);
        Assert.Contains("Additional stages may be scheduled", page);
        Assert.Contains("_saving || _queueAccepted", page);
    }

    [Fact]
    public void PromotionShowsRealBackendStagesAndRecoveryActions()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var page = File.ReadAllText(Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "DocumentIntake", "DocumentIntakeDetail.razor"));
        Assert.Contains("aria-labelledby=\"di-promotion-title\"", page);
        var emblemStart = page.IndexOf("<div class=\"di-promotion-emblem\"", StringComparison.Ordinal);
        Assert.True(emblemStart >= 0);
        var emblem = page[emblemStart..page.IndexOf("</div>", emblemStart, StringComparison.Ordinal)];
        Assert.Contains("stroke=\"#ffffff\"", emblem);
        Assert.DoesNotContain("<i ", emblem);
        Assert.Contains("GetDocumentIntakePromotionProgressAsync", page);
        Assert.Contains("progress?.CorrelationId == correlation", page);
        Assert.Contains("Step executed — awaiting final commit", page);
        Assert.Contains("Rolled back / not committed by this attempt", page);
        Assert.Contains("Retry promotion safely", page);
        Assert.Contains("OpenProgressSubmission", page);
        Assert.Contains("_promotionPolling?.Cancel()", page);
        Assert.Contains("/submissions/{result.TargetEntityId}", page);
    }

    [Fact]
    public void CorrectionUsesCenteredEnterpriseModalAndRetainsSaveErrors()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var folder = Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "DocumentIntake");
        var page = File.ReadAllText(Path.Combine(folder, "DocumentIntakeDetail.razor"));
        var css = File.ReadAllText(Path.Combine(folder, "DocumentIntakeDetail.razor.css"));
        Assert.DoesNotContain("<AppCrudDrawer @bind-Visible=\"_correctionDrawer\"", page);
        Assert.Contains("aria-labelledby=\"di-correction-title\"", page);
        Assert.Contains("di-resolve-dialog di-correction-dialog", page);
        var start = page.IndexOf("<EditForm EditContext=\"_correctionContext\"", StringComparison.Ordinal);
        var form = page[start..page.IndexOf("</EditForm>", start, StringComparison.Ordinal)];
        Assert.Contains("OnValidSubmit=\"SaveCorrectionAsync\"", form);
        Assert.Contains("type=\"submit\"", form);
        Assert.Contains("um-modal-footer", form);
        Assert.Contains("Original extraction", form);
        Assert.Contains("Knowledge normalized", form);
        Assert.Contains("@_correctionError", form);
        Assert.Contains("_correctionModal.FocusAsync()", page);
        Assert.Contains("Save correction failed: {ex.Message}", page);
        Assert.Contains(".di-correction-dialog { width: min(760px, 100%); }", css);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("Replacement value", false)]
    [InlineData("", false)]
    public void FieldReversalCannotChangeReviewedValue(string? value, bool valid)
    {
        var command = new Ams.Application.Features.DocumentIntake.ReviewDocumentIntakeFieldCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "PENDING", value, "Review reversed; values retained.", "test", Guid.NewGuid(), new byte[8]);
        var exception = Record.Exception(() => Ams.Application.Features.DocumentIntake.DocumentIntakeValidator.Validate(command));
        if (valid) Assert.Null(exception);
        else Assert.IsType<System.ComponentModel.DataAnnotations.ValidationException>(exception);
    }

    [Fact]
    public void ExtractedValuesUseCompactResponsiveComparisonWithoutRemovingReviewCapabilities()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var folder = Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "DocumentIntake");
        var page = File.ReadAllText(Path.Combine(folder, "DocumentIntakeDetail.razor"));
        var css = File.ReadAllText(Path.Combine(folder, "DocumentIntakeDetail.razor.css"));
        var reviewStart = page.IndexOf("<section class=\"intake-panel di-section-panel di-field-review\"", StringComparison.Ordinal);
        Assert.True(reviewStart >= 0);
        var review = page[reviewStart..page.IndexOf("</section>", reviewStart, StringComparison.Ordinal)];

        Assert.Contains("aria-labelledby=\"di-reviewed-fields\"", review);
        Assert.Contains("@_detail.DraftFields.Count fields", review);
        Assert.Contains("@foreach (var field in _detail.DraftFields)", review);
        foreach (var value in new[] { "field.FieldPath", "field.EntityTypeCode", "field.SourcePageNumber", "field.Confidence", "field.ReviewStatusCode", "field.ExtractedValue", "field.NormalizedValue", "field.ReviewedValue" })
            Assert.Contains(value, review);
        foreach (var label in new[] { "Original extraction", "Knowledge normalized", "Reviewed value", "Approve", "Correct", "Reject", "Reverse" })
            Assert.Contains(label, review);
        Assert.Contains("ReviewAsync(field, DocumentIntakeReviewStatuses.Approved, field.NormalizedValue ?? field.ExtractedValue)", review);
        Assert.Contains("ReviewAsync(field, DocumentIntakeReviewStatuses.Rejected, null)", review);
        Assert.Contains("OpenCorrection(field)", review);
        Assert.Contains("ReverseFieldReviewAsync(field)", review);
        Assert.Contains("AuthorizeView Policy=\"@Ams.Web.Security.DocumentIntakePolicies.Review\"", review);
        Assert.Contains("disabled=\"@(_saving || !CanReviewIssues)\"", review);

        var styleStart = css.IndexOf(".di-field-review {", StringComparison.Ordinal);
        Assert.True(styleStart >= 0);
        var reviewStyles = css[styleStart..css.IndexOf(".di-pipeline-list", styleStart, StringComparison.Ordinal)];
        Assert.Contains("grid-template-areas: \"identity values actions\"", reviewStyles);
        Assert.Contains("@container di-field-review (max-width: 1050px)", reviewStyles);
        Assert.Contains("@container di-field-review (max-width: 620px)", reviewStyles);
        Assert.Contains("grid-template-areas: \"identity\" \"values\" \"actions\"", reviewStyles);
        Assert.Contains("white-space: pre-wrap", reviewStyles);
        Assert.Contains("overflow-wrap: anywhere", reviewStyles);
        Assert.Contains("var(--um-surface)", reviewStyles);
        Assert.Contains("var(--um-text-primary)", reviewStyles);
        Assert.Contains(":focus-visible", reviewStyles);
        Assert.DoesNotContain("text-overflow: ellipsis", reviewStyles);
        Assert.DoesNotContain("!important", reviewStyles);
        Assert.DoesNotContain(".di-field-card header", css);
    }

    [Fact]
    public void ExtractedFieldReversalIsConfirmedAndPreservesValuesAndHistory()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var page = File.ReadAllText(Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "DocumentIntake", "DocumentIntakeDetail.razor"));
        var repository = File.ReadAllText(Path.Combine(root, "src", "Ams.Infrastructure", "Persistence", "Repositories", "DocumentIntakeRepository.cs"));
        Assert.Contains("@onclick=\"() => ReverseFieldReviewAsync(field)\"", page);
        Assert.Contains("confirmText: \"Reverse review\"", page);
        Assert.Contains("DocumentIntakeReviewStatuses.Pending, null", page);
        Assert.Contains("field.ReviewedValue ?? field.NormalizedValue ?? field.ExtractedValue", page);
        Assert.Contains("@PreviousStatus NOT IN(N'APPROVED',N'CORRECTED',N'REJECTED')", repository);
        Assert.Contains("WHEN @DecisionCode=N'PENDING' THEN CorrectedByUserId", repository);
        Assert.Contains("WHEN @DecisionCode=N'PENDING' THEN CorrectedDateUtc", repository);
        Assert.Contains("THEN N'REVIEW_REVERSED'", repository);
        Assert.Contains("ELSE @Previous END", repository);
    }

    [Theory]
    [InlineData("OPEN", true)]
    [InlineData("RESOLVED", true)]
    [InlineData("INVALID", false)]
    public void IssueStatusUpdatesValidateSupportedTransitions(string status, bool valid)
    {
        var command = new Ams.Application.Features.DocumentIntake.ResolveDocumentIntakeIssueCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), status, "Reviewed evidence", "test", Guid.NewGuid(), new byte[8]);
        var exception = Record.Exception(() => Ams.Application.Features.DocumentIntake.DocumentIntakeValidator.Validate(command));
        if (valid) Assert.Null(exception);
        else Assert.IsType<System.ComponentModel.DataAnnotations.ValidationException>(exception);
    }

    [Fact]
    public void IssueReviewSupportsCorrectionsAndAuditedReopening()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var page = File.ReadAllText(Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "DocumentIntake", "DocumentIntakeDetail.razor"));
        var repository = File.ReadAllText(Path.Combine(root, "src", "Ams.Infrastructure", "Persistence", "Repositories", "DocumentIntakeRepository.cs"));
        Assert.Contains("Revert to OPEN", page);
        Assert.Contains("Save & Revalidate", page);
        Assert.Contains("confirmText: \"Reopen issue\"", page);
        Assert.Contains("Review notes (optional)", page);
        Assert.Contains("Notes = reopen ? \"\" : issue.ResolutionNotes", page);
        Assert.Contains("@if (!_reopenIssue && CanCorrectIssue)", page);
        Assert.DoesNotContain("Select a field from this intake", page);
        Assert.Contains("_reopenIssue ? \"OPEN\" : \"RESOLVED\"", page);
        Assert.Contains("Confirmations.ConfirmAsync(\"Reopen intake issue\"", page);
        Assert.Contains("ResolvedByUserId=CASE WHEN @FinalStatus=N'OPEN' THEN NULL", repository);
        Assert.Contains("ResolvedDateUtc=CASE WHEN @FinalStatus=N'OPEN' THEN NULL", repository);
        Assert.Contains("OR @Pass=0 THEN N'OPEN'", repository);
        Assert.Contains("N'ISSUE_REVIEW'", repository);
    }

    [Fact]
    public void ResolveIssueUsesCenteredPopupWithConnectedSubmit()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var folder = Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "DocumentIntake");
        var page = File.ReadAllText(Path.Combine(folder, "DocumentIntakeDetail.razor"));
        var css = File.ReadAllText(Path.Combine(folder, "DocumentIntakeDetail.razor.css"));
        Assert.DoesNotContain("<AppCrudDrawer @bind-Visible=\"_issueDrawer\"", page);
        Assert.Contains("aria-labelledby=\"di-resolve-title\"", page);
        var formStart = page.IndexOf("<EditForm EditContext=\"_issueContext\"", StringComparison.Ordinal);
        var form = page[formStart..page.IndexOf("</EditForm>", formStart, StringComparison.Ordinal)];
        Assert.Contains("OnValidSubmit=\"ResolveIssueAsync\"", form);
        Assert.Contains("type=\"submit\"", form);
        Assert.Contains("um-modal-footer", form);
        Assert.Contains("_resolveModal.FocusAsync()", page);
        Assert.Contains("position: fixed", css);
        Assert.Contains("place-items: center", css);
    }

    [Fact]
    public void IssuePopupStaysBelowSharedConfirmation()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var web = Path.Combine(root, "src", "Ams.Web");
        var pageCss = File.ReadAllText(Path.Combine(web, "Components", "Pages", "DocumentIntake", "DocumentIntakeDetail.razor.css"));
        var sharedCss = File.ReadAllText(Path.Combine(web, "wwwroot", "css", "enterprise.css"));
        var parentLayer = System.Text.RegularExpressions.Regex.Match(pageCss, @"\.di-resolve-backdrop\s*\{[^}]*z-index:\s*(\d+)");
        var confirmationLayer = System.Text.RegularExpressions.Regex.Match(sharedCss, @"\.app-modal-backdrop\s*\{[^}]*z-index:\s*(\d+)");
        Assert.True(parentLayer.Success);
        Assert.True(confirmationLayer.Success);
        Assert.True(int.Parse(parentLayer.Groups[1].Value) < int.Parse(confirmationLayer.Groups[1].Value));
    }

    [Fact]
    public void SubmissionIntakeDataColumnsExposeAccessibleSorting()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var page = File.ReadAllText(Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "SubmissionIntakeQueue.razor"));
        Assert.Contains("aria-sort=\"@SortDirection(column.Key)\"", page);
        Assert.Contains("@onclick=\"() => ToggleSort(column.Key)\"", page);
        foreach (var column in new[] { "intake", "business", "priority", "source", "lob", "premium", "status", "received" })
            Assert.Contains($"(\"{column}\",", page);
        Assert.Contains("query.OrderByDescending(SortValue)", page);
        Assert.Contains("query.OrderBy(SortValue)", page);
    }

    [Fact]
    public void SubmissionIntakeShortcutOpensExistingAuthorizedCreateDialog()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var pages = Path.Combine(root, "src", "Ams.Web", "Components", "Pages");
        var submission = File.ReadAllText(Path.Combine(pages, "SubmissionIntakeQueue.razor"));
        var center = File.ReadAllText(Path.Combine(pages, "DocumentIntake", "DocumentIntakeCenter.razor"));
        var capture = submission.IndexOf("@onclick=\"OpenCapture\"", StringComparison.Ordinal);
        var shortcut = submission.IndexOf("/operations/document-intake?create=true", StringComparison.Ordinal);
        Assert.True(capture >= 0 && shortcut > capture);
        Assert.True(shortcut < submission.IndexOf("Nav.NavigateTo(\"/submissions\")", StringComparison.Ordinal));
        Assert.Contains("SupplyParameterFromQuery(Name = \"create\")", center);
        Assert.Contains("if (_createOnArrivalHandled) return;", center);
        Assert.Contains("if (authorization.Succeeded) OpenCreate();", center);
        Assert.Contains("AuthorizationService.AuthorizeAsync(authenticationState.User, null, Ams.Web.Security.DocumentIntakePolicies.Upload)", center);
    }

    [Fact]
    public void WorkspaceSeparatesMastheadAndStylesNavLinkOutput()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var folder = Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "DocumentIntake");
        var page = File.ReadAllText(Path.Combine(folder, "DocumentIntakeWorkspace.razor"));
        var css = File.ReadAllText(Path.Combine(folder, "DocumentIntakeWorkspace.razor.css"));
        var detail = File.ReadAllText(Path.Combine(folder, "DocumentIntakeDetail.razor"));
        Assert.Contains("intake-masthead", page);
        Assert.Contains("<svg class=\"intake-brand-mark\"", page);
        Assert.Contains("fill=\"#172F70\"", page);
        Assert.Contains("stroke=\"#FFFFFF\"", page);
        Assert.DoesNotContain("bi-intersect", page);
        Assert.DoesNotContain("intake-brand-icon", css);
        Assert.DoesNotContain("intake-governance", page);
        Assert.DoesNotContain("intake-governance", css);
        Assert.DoesNotContain("overflow-x: auto", css[..css.IndexOf(".intake-content", StringComparison.Ordinal)]);
        Assert.True(page.IndexOf("</header>", StringComparison.Ordinal) < page.IndexOf("<nav", StringComparison.Ordinal));
        Assert.Contains(".intake-nav ::deep a {", css);
        Assert.Contains(".intake-nav ::deep a.active", css);
        Assert.Contains(".intake-nav ::deep a:focus-visible", css);
        Assert.DoesNotContain(".theme-dark .intake-nav", css);
        Assert.Contains("di-record-header", detail);
        Assert.Contains("@onclick=\"QueueAsync\"", detail);
        Assert.Contains("@onclick=\"PromoteAsync\"", detail);
    }

    [Fact]
    public void DetailUsesReadableIconsAndNonStretchingSectionRows()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var folder = Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "DocumentIntake");
        var page = File.ReadAllText(Path.Combine(folder, "DocumentIntakeDetail.razor"));
        var css = File.ReadAllText(Path.Combine(folder, "DocumentIntakeDetail.razor.css"));
        Assert.Contains("No source documents yet", page);
        Assert.Contains("Processing has not started", page);
        Assert.Contains("No issues recorded", page);
        Assert.Contains("grid-auto-rows: min-content", css);
        Assert.Contains(".di-section-heading > span > i", css);
        Assert.Contains("color: #fff; font-size: 1.2rem; opacity: 1", css);
        Assert.Contains(".di-property > span", css);
        Assert.Contains("text-align: left", css);
    }

    [Fact]
    public void CenterUsesRedesignedMetricsAndExplicitAlignedColumns()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var folder = Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "DocumentIntake");
        var page = File.ReadAllText(Path.Combine(folder, "DocumentIntakeCenter.razor"));
        var queue = File.ReadAllText(Path.Combine(folder, "DocumentIntakeQueue.razor"));
        var css = File.ReadAllText(Path.Combine(folder, "DocumentIntakeQueue.razor.css"));
        var centerCss = File.ReadAllText(Path.Combine(folder, "DocumentIntakeCenter.razor.css"));
        var glyphRuleStart = centerCss.IndexOf(".di-center-kpi__icon > i {", StringComparison.Ordinal);
        Assert.True(glyphRuleStart >= 0);
        var glyphRule = centerCss[glyphRuleStart..centerCss.IndexOf('}', glyphRuleStart)];
        Assert.Contains("color: #fff", glyphRule);
        Assert.Contains("font-size: 1.4rem", glyphRule);
        var enterpriseCss = File.ReadAllText(Path.Combine(root, "src", "Ams.Web", "wwwroot", "css", "enterprise.css"));
        var lightIconSelectors = enterpriseCss.Split('\n')
            .Where(line => line.Contains("):not(.di-center-kpi__icon) :is(i, .bi, svg, img)", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(3, lightIconSelectors.Length);
        Assert.Contains(lightIconSelectors, line => line.StartsWith(":root:not([data-theme=\"dark\"])", StringComparison.Ordinal));
        Assert.Contains(lightIconSelectors, line => line.StartsWith("[data-theme=\"light\"]", StringComparison.Ordinal));
        Assert.Contains(lightIconSelectors, line => line.StartsWith(".ams-shell:not(.theme-dark)", StringComparison.Ordinal));
        Assert.Contains("di-center-kpi__footer", page);
        Assert.Contains("aria-pressed", page);
        Assert.Contains("CenterPresentation=\"true\"", page);
        Assert.Contains("<colgroup>", queue);
        Assert.Contains("table-layout: fixed", css);
        Assert.Contains(".di-center-queue .di-enterprise-table td { text-align: left", css);
        Assert.Contains(".di-center-queue .di-enterprise-table .di-action-cell { text-align: right", css);
    }

    [Fact]
    public void NewIntakeUsesCenteredNativeModalAndConnectedFormSubmission()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var page = File.ReadAllText(Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "DocumentIntake", "DocumentIntakeCenter.razor"));
        var css = File.ReadAllText(Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "DocumentIntake", "DocumentIntakeCenter.razor.css"));
        Assert.DoesNotContain("AppCrudDrawer", page);
        Assert.Contains("role=\"dialog\" aria-modal=\"true\" aria-labelledby=\"di-create-title\"", page);
        Assert.Contains("OnValidSubmit=\"CreateAsync\"", page);
        var form = page[page.IndexOf("<EditForm", StringComparison.Ordinal)..page.IndexOf("</EditForm>", StringComparison.Ordinal)];
        Assert.Contains("type=\"submit\"", form);
        Assert.Contains("um-modal-body", form);
        Assert.Contains("um-modal-footer", form);
        Assert.Contains("if (_saving) return;", page);
        Assert.Contains("position: fixed; inset: 0", css);
        Assert.Contains("place-items: center", css);
        Assert.Contains("var(--um-surface)", css);
        Assert.DoesNotContain(".theme-dark", css);
    }
}
