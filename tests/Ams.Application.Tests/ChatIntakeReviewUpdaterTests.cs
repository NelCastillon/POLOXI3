using System.ComponentModel.DataAnnotations;
using Ams.Application.Features.ChatIntake;
using Xunit;

namespace Ams.Application.Tests;

public sealed class ChatIntakeReviewUpdaterTests
{
    [Fact]
    public void ChatChoices_UseSameCreationFlagsAndPreserveUnrelatedRequirements()
    {
        var draft=new ChatIntakeDraft { ContextAccountId=Guid.NewGuid(), ContextOpportunityId=Guid.NewGuid(), Facts=new() { CreateNewAccount=true, OpportunityName="Reviewed from chat", UnresolvedInstructions=["Need supporting document"] } };
        draft.Resolution.AccountId=Guid.NewGuid();
        draft.Resolution.OpportunityId=Guid.NewGuid();
        ChatIntakeReviewUpdater.ApplyChatChoices(draft);
        Assert.True(draft.Resolution.CreateNewAccount);
        Assert.True(draft.Resolution.CreateNewOpportunity);
        Assert.Null(draft.Resolution.AccountId);
        Assert.Null(draft.Resolution.OpportunityId);
        Assert.Null(draft.ContextAccountId);
        Assert.Null(draft.ContextOpportunityId);
        Assert.Equal("Need supporting document",Assert.Single(draft.Facts.UnresolvedInstructions));
        Assert.Equal("Reviewed from chat",draft.Facts.OpportunityName);
    }
    [Fact]
    public void ChatChoices_NullDoesNotInferCreationAndFalseCancelsChoice()
    {
        var draft=new ChatIntakeDraft();
        ChatIntakeReviewUpdater.ApplyChatChoices(draft);
        Assert.False(draft.Resolution.CreateNewAccount);
        draft.Resolution.CreateNewAccount=true;
        draft.Facts.CreateNewAccount=false;
        ChatIntakeReviewUpdater.ApplyChatChoices(draft);
        Assert.False(draft.Resolution.CreateNewAccount);
    }
    [Fact]
    public void Apply_UpdatesInlineFactsAndClearsStaleIdentityContext()
    {
        var draft=new ChatIntakeDraft { ContextAccountId=Guid.NewGuid(), ContextOpportunityId=Guid.NewGuid(), Facts=new() { BusinessName="Previous insured", UnresolvedInstructions=["Find account", "Other requirement"] } };
        var request=new ChatIntakeDecisions { InlineReview=new() { BusinessName=" Reviewed insured ", Email="review@example.com", Phone="415-555-0123", OpportunityName="Reviewed opportunity" }, ResolvedInstructions=["Find account"] };
        ChatIntakeReviewUpdater.Apply(draft,request);
        Assert.Equal("Reviewed insured",draft.Facts.BusinessName);
        Assert.Equal("Reviewed opportunity",draft.Facts.OpportunityName);
        Assert.Equal("review@example.com",draft.Facts.Email);
        Assert.Null(draft.ContextAccountId);
        Assert.Null(draft.ContextOpportunityId);
        Assert.Equal("Other requirement",Assert.Single(draft.Facts.UnresolvedInstructions));
        Assert.Equal("Find account",Assert.Single(draft.Facts.Provenance).SourceQuote);
    }

    [Fact]
    public void Apply_RejectsInvalidDetailsAndUnknownAcknowledgements()
    {
        Assert.Throws<ValidationException>(()=>ChatIntakeReviewUpdater.Apply(new(),new() { InlineReview=new() { BusinessName="", Phone=new string('1',31) } }));
        Assert.Throws<ValidationException>(()=>ChatIntakeReviewUpdater.Apply(new(),new() { ResolvedInstructions=["Not in draft"] }));
    }
}
