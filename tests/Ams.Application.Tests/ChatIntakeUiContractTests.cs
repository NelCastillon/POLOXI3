using Xunit;

namespace Ams.Application.Tests;

public sealed class ChatIntakeUiContractTests
{
    private static string PagePath => Path.Combine(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..")), "src", "Ams.Web", "Components", "Pages", "ChatAiIntake.razor");
    [Fact]
    public void InlineEntry_OffersDraftOnlyAccountAndOpportunityReview()
    {
        var page = File.ReadAllText(PagePath);
        Assert.Contains("id=\"cai-insured-name\"", page);
        Assert.Contains("id=\"cai-account-email\"", page);
        Assert.Contains("id=\"cai-opportunity-name\"", page);
        Assert.Contains("No eligible opportunities", page);
        Assert.Contains("InlineReview = _inline", page);
        Assert.Contains("ResolvedInstructions = _resolvedInstructions.ToList()", page);
        Assert.Contains("Nothing is created until final approval", page);
    }
    [Fact]
    public void ModelSelection_LoadsDatabaseDefaultAndSendsDeploymentIdentity()
    {
        var page = File.ReadAllText(PagePath);
        Assert.Contains("id=\"cai-model\"", page);
        Assert.Contains("GetChatIntakeModelsAsync()", page);
        Assert.Contains("Configured default:", page);
        Assert.Contains("_models.FirstOrDefault(m => m.IsDefault)?.ModelDeploymentId", page);
        Assert.Contains("new(_composer.Message, _draft.Version, _selectedModelId)", page);
    }
    [Fact]
    public void NewContact_IsStructuredPreviewAndExplicitlyConfirmed()
    {
        var page = File.ReadAllText(PagePath);
        Assert.Contains("aria-label=\"New contact preview\"", page);
        Assert.Contains("created only with final submission approval", page);
        Assert.Contains("Also create the account-linked contact:", page);
        Assert.Contains("@approvedContact.FirstName @approvedContact.LastName", page);
    }
    [Fact]
    public void RelatedRequests_AreSeparateFromNotesAndKnowledgeCannotAuthorize()
    {
        var page = File.ReadAllText(PagePath);
        Assert.Contains("aria-label=\"Structured submission fields\"", page);
        Assert.Contains("aria-label=\"Related submission requests\"", page);
        Assert.Contains("structured changes, not notes", page);
        Assert.Contains("Knowledge mapping advice · advisory only", page);
        Assert.Contains("do not select operational records or authorize changes", page);
    }
    [Fact]
    public void DocumentLinks_AreReviewedAndNeverMoveExistingLinks()
    {
        var page = File.ReadAllText(PagePath);
        Assert.Contains("aria-label=\"Reviewed document links\"", page);
        Assert.Contains("Existing record links will not be moved", page);
        Assert.Contains("reviewed documents without moving existing links", page);
    }

    [Fact]
    public void RecordChoices_AlignCheckboxesBesideLabelsAndClearConflictingSelections()
    {
        var page = File.ReadAllText(PagePath);
        var css = File.ReadAllText(PagePath + ".css");
        Assert.Contains("@bind:after=\"AccountSelected\"", page);
        Assert.Contains("@bind:after=\"OpportunitySelected\"", page);
        Assert.Contains("<input id=\"cai-new-account\" type=\"checkbox\"", page);
        Assert.Contains("<label for=\"cai-new-account\">", page);
        Assert.Contains("<label for=\"cai-new-opportunity\">", page);
        Assert.Contains("if (_accountId.HasValue) _newAccount = false;", page);
        Assert.Contains("if (_newOpportunity) _opportunityId = null;", page);
        Assert.DoesNotContain("class=\"cai-choice", page);
        Assert.Contains("grid-template-columns:1rem minmax(0,1fr); align-items:center;", css);
        Assert.Contains("width:1rem; height:1rem; min-height:0; margin:0; padding:0;", css);
        Assert.Contains(".cai-link-section { display:grid;", css);
        Assert.Contains(".cai-decision-footer .um-btn { width:100%; justify-content:center; min-height:44px; }", css);
    }

    [Fact]
    public void DarkUserBubble_HasExplicitLightBodyAndMetadataColors()
    {
        var page = File.ReadAllText(PagePath);
        var css = File.ReadAllText(PagePath + ".css");
        Assert.Contains("<div class=\"cai-message-body\">@message.Content</div>", page);
        Assert.DoesNotContain("<p>@message.Content</p>", page);
        Assert.Contains("--cai-message-text:#ffffff; --cai-message-caption:#dbeafe", css);
        Assert.Contains(".cai-message-body { margin:0; color:var(--cai-message-text)", css);
        Assert.Contains(".cai-message-meta strong,.cai-message-meta time { color:var(--cai-message-caption); }", css);
    }

    [Fact]
    public void Composer_UsesNativeIsolationAnchorAndFullWidthInput()
    {
        var page = File.ReadAllText(PagePath);
        var css = File.ReadAllText(PagePath + ".css");
        Assert.Contains("<div class=\"cai-composer\"><EditForm", page);
        Assert.Contains("<textarea id=\"cai-message\"", page);
        Assert.Contains("@bind:event=\"oninput\"", page);
        Assert.Contains(".cai-composer textarea {", css);
        Assert.Contains("max-width:none", css);
        Assert.DoesNotContain(".cai-composer ::deep textarea", css);
        Assert.DoesNotContain("class=\"cai-hero\"", page);
        Assert.Contains(".cai-command-header h1", css);
    }

    [Fact]
    public void GuidedChecklist_UsesActualDraftAndCannotBypassApproval()
    {
        var page = File.ReadAllText(PagePath);
        Assert.Contains("_draft?.Facts.BusinessName", page);
        Assert.Contains("_draft?.Facts.EffectiveDate", page);
        Assert.Contains("FocusDetailAsync(item.Prompt)", page);
        Assert.Contains("await _messageInput.FocusAsync()", page);
        Assert.Contains("Captured details are not approval", page);
        Assert.Contains("if (_draft is null || _busy || !_showConfirm || !_approvalAccepted || !_draft.Resolution.CanCreate || HasUnsavedChanges) return;", page);
        Assert.Contains("_approvalAccepted = false;", page);
        Assert.Contains("disabled=\"@(_busy || !_approvalAccepted)\"", page);
        Assert.Contains("Reviewed document names", page);
        Assert.Contains("Reviewed task details", page);
        Assert.Contains("<NavigationLock ConfirmExternalNavigation=\"@HasUnsavedChanges\"", page);
        Assert.Contains("cai-unsaved-title", page);
        Assert.Contains("Your message has not been analyzed", page);
        Assert.Contains("aria-modal=\"true\"", page);
        Assert.Contains("StableRequestId(draft.ChatIntakeDraftId, draft.Version)", page);
        Assert.Contains("/submissions/{result.SubmissionId}", page);
    }
}
