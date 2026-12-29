namespace Ams.Application.Abstractions.Persistence;

public enum CrmResourceKind
{
    Account,
    AccountNote,
    Contact,
    Lead,
    LeadContact,
    LeadInterestLine,
    LeadCommunication,
    LeadCampaignEnrollment,
    LeadDocument,
    LeadScoringRule,
    LeadEngagementFactor,
    Opportunity,
    OpportunityLine,
    OpportunityActivity,
    OpportunitySubmission,
    OpportunityCompetitor,
    Submission,
    SubmissionMarket,
    SubmissionQuote,
    SubmissionIntakeQuestion,
    SubmissionProposal,
    SubmissionQuoteRequest,
    SubmissionBindRequest,
    SubmissionBindApproval,
    SubmissionReadinessRequirement,
    SubmissionPolicy,
    SubmissionProposalDispatch,
    SubmissionProposalProvider,
    SubmissionProposalReview,
    SubmissionCustomerAuthorization,
    PolicyCancellation,
    PolicyNonRenewal,
    PolicyCheck,
    PolicyCheckItem,
    PolicyCheckDiscrepancy,
    PolicyTransaction,
    PolicyTerm,
    ComplianceDocument,
    ComplianceAudience,
    PolicyCertificate,
    CertificateHolder,
    RenewalCase,
    RenewalOffer
}

public sealed record CrmResourceOwner(Guid TenantId, Guid? ParentId);

public interface ICrmResourceAccessRepository
{
    Task<CrmResourceOwner?> GetOwnerAsync(CrmResourceKind kind, Guid resourceId, CancellationToken cancellationToken = default);
}
