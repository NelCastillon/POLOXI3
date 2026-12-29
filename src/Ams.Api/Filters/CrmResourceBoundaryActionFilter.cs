using Ams.Api.Security;
using Ams.Application.Abstractions.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Ams.Api.Filters;

public sealed class CrmResourceBoundaryActionFilter(ICrmResourceAccessRepository repository) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var controller = (context.ActionDescriptor as ControllerActionDescriptor)?.ControllerName;
        if (controller is not ("Leads" or "Opportunities" or "Submissions" or "Contacts" or "AccountNotes" or "PolicyCancellations" or "NonRenewals" or "PolicyChecks" or "PolicyLifecycle" or "Compliance" or "CertificateWorkflow" or "PolicyCertificates" or "RenewalRetention"))
        {
            await next();
            return;
        }

        var tenantId = AuthenticatedRequestContext.GetTenantId(context.HttpContext.User);
        if (context.HttpContext.User.Identity?.IsAuthenticated != true || tenantId is null || tenantId == Guid.Empty)
        {
            context.Result = new UnauthorizedResult();
            return;
        }

        var lead = controller == "Leads";
        var submission = controller == "Submissions";
        var contact = controller == "Contacts";
        var accountNote = controller == "AccountNotes";
        var servicing = controller is "PolicyCancellations" or "NonRenewals" or "PolicyChecks" or "PolicyLifecycle";
        var compliance = controller == "Compliance";
        var certificate = controller is "CertificateWorkflow" or "PolicyCertificates";
        var renewal = controller == "RenewalRetention";
        if (compliance && context.ActionArguments.ContainsKey("tenantId"))
            context.ActionArguments["tenantId"] = tenantId.Value;
        var rootId = ReadGuid(context, "id") ?? (lead ? ReadGuid(context, "leadId") : null);
        var resources = renewal ? RenewalResources : compliance ? ComplianceResources : certificate ? CertificateResources : servicing ? PolicyResources : accountNote ? AccountNoteResources : contact ? ContactResources : submission ? SubmissionResources : lead ? LeadResources : OpportunityResources;
        var rootKind = controller switch
        {
            "PolicyCancellations" => CrmResourceKind.PolicyCancellation,
            "NonRenewals" => CrmResourceKind.PolicyNonRenewal,
            "PolicyChecks" => CrmResourceKind.PolicyCheck,
            "Compliance" => CrmResourceKind.ComplianceDocument,
            "RenewalRetention" => context.HttpContext.Request.Path.Value?.Contains("/offers/", StringComparison.OrdinalIgnoreCase) == true ? CrmResourceKind.RenewalOffer : CrmResourceKind.RenewalCase,
            _ => accountNote ? CrmResourceKind.AccountNote : contact ? CrmResourceKind.Contact : submission ? CrmResourceKind.Submission : lead ? CrmResourceKind.Lead : CrmResourceKind.Opportunity
        };
        if (rootId.HasValue && !await CheckAsync(rootKind, rootId.Value, tenantId.Value, null, context))
            return;

        foreach (var resource in resources)
        {
            var parentId = resource.ParentRouteName is not null ? ReadGuid(context, resource.ParentRouteName) ?? ReadBodyGuid(context, resource.ParentBodyName)
                : resource.CheckRootParent ? rootId : null;
            var resourceId = ReadGuid(context, resource.RouteName);
            if (resourceId.HasValue && !await CheckAsync(resource.Kind, resourceId.Value, tenantId.Value, parentId, context))
                return;

            foreach (var argument in context.ActionArguments.Values)
            {
                var value = argument?.GetType().GetProperty(resource.BodyName)?.GetValue(argument);
                if (value is Guid bodyId && bodyId != Guid.Empty && bodyId != resourceId
                    && !await CheckAsync(resource.Kind, bodyId, tenantId.Value, parentId, context))
                    return;
                if (value is IEnumerable<Guid> bodyIds)
                    foreach (var itemId in bodyIds.Distinct())
                        if (!await CheckAsync(resource.Kind, itemId, tenantId.Value, parentId, context))
                            return;
            }
        }

        await next();
    }

    private async Task<bool> CheckAsync(CrmResourceKind kind, Guid id, Guid tenantId, Guid? parentId, ActionExecutingContext context)
    {
        var owner = await repository.GetOwnerAsync(kind, id, context.HttpContext.RequestAborted);
        if (owner is null || owner.TenantId != tenantId || (parentId.HasValue && owner.ParentId != parentId))
        {
            context.Result = new NotFoundResult();
            return false;
        }
        return true;
    }

    private static Guid? ReadGuid(ActionExecutingContext context, string name)
        => context.ActionArguments.TryGetValue(name, out var value) && value is Guid id ? id : null;

    private static Guid? ReadBodyGuid(ActionExecutingContext context, string? name)
    {
        if (name is null) return null;
        foreach (var argument in context.ActionArguments.Values)
            if (argument?.GetType().GetProperty(name)?.GetValue(argument) is Guid id && id != Guid.Empty)
                return id;
        return null;
    }

    private sealed record ResourceBinding(CrmResourceKind Kind, string RouteName, string BodyName, bool CheckRootParent = true, string? ParentRouteName = null, string? ParentBodyName = null);

    private static readonly ResourceBinding[] PolicyResources =
    [
        new(CrmResourceKind.SubmissionPolicy, "policyId", "PolicyId", false),
        new(CrmResourceKind.Account, "accountId", "AccountId", false),
        new(CrmResourceKind.SubmissionQuote, "quoteId", "QuoteId", false),
        new(CrmResourceKind.Submission, "submissionId", "RemarketSubmissionId", false),
        new(CrmResourceKind.PolicyCancellation, "cancellationId", "CancellationId", false, "policyId", "PolicyId"),
        new(CrmResourceKind.PolicyNonRenewal, "nonRenewalId", "NonRenewalId", false),
        new(CrmResourceKind.PolicyCheck, "policyCheckId", "PolicyCheckId", false),
        new(CrmResourceKind.PolicyCheckItem, "itemId", "PolicyCheckItemId", false, "policyCheckId", "PolicyCheckId"),
        new(CrmResourceKind.PolicyCheckDiscrepancy, "discrepancyId", "PolicyCheckDiscrepancyId", false),
        new(CrmResourceKind.PolicyTransaction, "policyTransactionId", "PolicyTransactionId", false, "policyId", "PolicyId"),
        new(CrmResourceKind.PolicyTransaction, "parentPolicyTransactionId", "ParentPolicyTransactionId", false, "policyId", "PolicyId"),
        new(CrmResourceKind.PolicyTransaction, "supersedesPolicyTransactionId", "SupersedesPolicyTransactionId", false, "policyId", "PolicyId"),
        new(CrmResourceKind.PolicyTerm, "policyTermId", "PolicyTermId", false, "policyId", "PolicyId")
    ];

    private static readonly ResourceBinding[] RenewalResources =
    [
        new(CrmResourceKind.RenewalCase, "retentionCaseId", "RetentionCaseId", false),
        new(CrmResourceKind.SubmissionPolicy, "policyId", "PolicyId", false),
        new(CrmResourceKind.Account, "accountId", "AccountId", false)
    ];

    private static readonly ResourceBinding[] ComplianceResources =
    [
        new(CrmResourceKind.ComplianceDocument, "policyId", "PolicyDocumentId", false),
        new(CrmResourceKind.ComplianceAudience, "audienceId", "AudienceId")
    ];

    private static readonly ResourceBinding[] CertificateResources =
    [
        new(CrmResourceKind.PolicyCertificate, "certificateId", "CertificateId", false),
        new(CrmResourceKind.CertificateHolder, "certificateHolderId", "CertificateHolderId", false),
        new(CrmResourceKind.SubmissionPolicy, "policyId", "PolicyId", false)
    ];

    private static readonly ResourceBinding[] ContactResources =
    [
        new(CrmResourceKind.Account, "accountId", "AccountId", false),
        new(CrmResourceKind.Contact, "parentContactId", "ParentContactId", false)
    ];

    private static readonly ResourceBinding[] AccountNoteResources =
    [
        new(CrmResourceKind.Account, "accountId", "AccountId", false)
    ];

    private static readonly ResourceBinding[] SubmissionResources =
    [
        new(CrmResourceKind.Submission, "submissionId", "SubmissionId", false),
        new(CrmResourceKind.Opportunity, "opportunityId", "OpportunityId", false),
        new(CrmResourceKind.SubmissionMarket, "marketId", "SubmissionMarketId"),
        new(CrmResourceKind.SubmissionMarket, "submissionMarketId", "SubmissionMarketId"),
        new(CrmResourceKind.SubmissionQuote, "quoteId", "QuoteId"),
        new(CrmResourceKind.SubmissionQuote, "quoteId", "QuoteIds"),
        new(CrmResourceKind.SubmissionIntakeQuestion, "intakeQuestionId", "IntakeQuestionId"),
        new(CrmResourceKind.SubmissionProposal, "proposalId", "ProposalId"),
        new(CrmResourceKind.SubmissionQuoteRequest, "quoteRequestId", "QuoteRequestId"),
        new(CrmResourceKind.SubmissionBindRequest, "bindRequestId", "PolicyBindTransactionId"),
        new(CrmResourceKind.SubmissionBindApproval, "approvalId", "BindApprovalId", false, "bindRequestId"),
        new(CrmResourceKind.SubmissionReadinessRequirement, "requirementId", "ReadinessRequirementId", false),
        new(CrmResourceKind.SubmissionPolicy, "policyId", "PolicyId"),
        new(CrmResourceKind.SubmissionProposalDispatch, "dispatchId", "ProposalDeliveryDispatchId"),
        new(CrmResourceKind.SubmissionProposalProvider, "providerId", "ProposalDeliveryProviderId", false),
        new(CrmResourceKind.SubmissionProposalReview, "reviewId", "ProposalReviewId"),
        new(CrmResourceKind.SubmissionCustomerAuthorization, "customerAuthorizationId", "CustomerAuthorizationId")
    ];

    private static readonly ResourceBinding[] LeadResources =
    [
        new(CrmResourceKind.LeadContact, "contactId", "ContactId"),
        new(CrmResourceKind.LeadInterestLine, "interestLineId", "InterestLineId"),
        new(CrmResourceKind.LeadCommunication, "communicationId", "CommunicationId"),
        new(CrmResourceKind.LeadCampaignEnrollment, "enrollmentId", "EnrollmentId"),
        new(CrmResourceKind.LeadDocument, "documentId", "DocumentId"),
        new(CrmResourceKind.LeadScoringRule, "scoringRuleId", "ScoringRuleId"),
        new(CrmResourceKind.LeadEngagementFactor, "engagementFactorId", "EngagementFactorId")
    ];

    private static readonly ResourceBinding[] OpportunityResources =
    [
        new(CrmResourceKind.OpportunityLine, "lineId", "OpportunityLineId"),
        new(CrmResourceKind.OpportunityActivity, "activityId", "ActivityId"),
        new(CrmResourceKind.OpportunitySubmission, "submissionId", "SubmissionId"),
        new(CrmResourceKind.OpportunityCompetitor, "competitorId", "CompetitorId")
    ];
}
