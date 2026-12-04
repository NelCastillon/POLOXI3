using Xunit;

namespace Ams.Application.Tests;

public sealed class ChatIntakeUiContractTests
{
    private static string PagePath => Path.Combine(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..")), "src", "Ams.Web", "Components", "Pages", "ChatAiIntake.razor");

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
        Assert.Contains("if (_draft is null || _busy || !_draft.Resolution.CanCreate || DecisionsChanged) return;", page);
        Assert.Contains("aria-modal=\"true\"", page);
        Assert.Contains("StableRequestId(draft.ChatIntakeDraftId, draft.Version)", page);
        Assert.Contains("/submissions/{result.SubmissionId}", page);
    }
}
