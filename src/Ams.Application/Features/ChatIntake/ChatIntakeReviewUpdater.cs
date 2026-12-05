using System.ComponentModel.DataAnnotations;
using Ams.Application.Common.Validation;

namespace Ams.Application.Features.ChatIntake;

public static class ChatIntakeReviewUpdater
{
    public static void ApplyChatChoices(ChatIntakeDraft draft)
    {
        var facts = draft.Facts;
        if (facts.CreateNewAccount is bool account) draft.Resolution.CreateNewAccount = account;
        if (facts.CreateNewOpportunity is bool opportunity) draft.Resolution.CreateNewOpportunity = opportunity;
        if (draft.Resolution.CreateNewAccount)
        {
            draft.Resolution.AccountId = null;
            draft.ContextAccountId = null;
            draft.Resolution.CreateNewOpportunity = true;
        }
        if (draft.Resolution.CreateNewOpportunity)
        {
            draft.Resolution.OpportunityId = null;
            draft.ContextOpportunityId = null;
        }
    }
    public static void Apply(ChatIntakeDraft draft, ChatIntakeDecisions request)
    {
        draft.Facts.CreateNewAccount = request.CreateNewAccount;
        draft.Facts.CreateNewOpportunity = request.CreateNewOpportunity;
        if (request.InlineReview is { } review)
        {
            review.Email = ContactValueFormatter.Email(review.Email);
            review.Phone = ContactValueFormatter.Phone(review.Phone);
            Validator.ValidateObject(review, new ValidationContext(review), true);
            var name = review.BusinessName.Trim();
            if (!string.Equals(name, draft.Facts.BusinessName?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                draft.ContextAccountId = null;
                draft.ContextOpportunityId = null;
            }
            draft.Facts.BusinessName = name;
            draft.Facts.Email = string.IsNullOrWhiteSpace(review.Email) ? null : review.Email.Trim();
            draft.Facts.Phone = string.IsNullOrWhiteSpace(review.Phone) ? null : review.Phone.Trim();
            draft.Facts.OpportunityName = string.IsNullOrWhiteSpace(review.OpportunityName) ? null : review.OpportunityName.Trim();
        }
        if (request.ResolvedInstructions.Count > 50 || request.ResolvedInstructions.Any(i => !draft.Facts.UnresolvedInstructions.Contains(i, StringComparer.Ordinal)))
            throw new ValidationException("An acknowledged instruction does not match the current draft. Refresh before applying choices.");
        foreach (var instruction in request.ResolvedInstructions)
        {
            draft.Facts.UnresolvedInstructions.RemoveAll(i => string.Equals(i, instruction, StringComparison.Ordinal));
            draft.Facts.Provenance.Add(new("reviewedInstruction", instruction, null, "User review"));
        }
    }
}
