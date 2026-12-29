using Ams.Application.Abstractions.Persistence;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class CrmResourceAccessRepository(ISqlConnectionFactory connectionFactory) : ICrmResourceAccessRepository
{
    public async Task<CrmResourceOwner?> GetOwnerAsync(CrmResourceKind kind, Guid resourceId, CancellationToken cancellationToken = default)
    {
        var servicingSql = BuildPolicyOwnershipSql(kind);
        if (servicingSql is not null)
        {
            using var servicingConnection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
            return await servicingConnection.QuerySingleOrDefaultAsync<CrmResourceOwner>(new CommandDefinition(servicingSql, new { ResourceId = resourceId }, cancellationToken: cancellationToken));
        }
        if (kind is CrmResourceKind.Account or CrmResourceKind.AccountNote or CrmResourceKind.Contact)
        {
            var clientSql = kind switch
            {
                CrmResourceKind.Account => "SELECT TenantId, CAST(NULL AS uniqueidentifier) AS ParentId FROM Client.Account WHERE AccountId = @ResourceId AND IsDeleted = 0;",
                CrmResourceKind.AccountNote => "SELECT note.TenantId, note.AccountId AS ParentId FROM Client.AccountNote note JOIN Client.Account account ON account.AccountId = note.AccountId AND account.TenantId = note.TenantId AND account.IsDeleted = 0 WHERE note.AccountNoteId = @ResourceId AND note.IsDeleted = 0;",
                _ => "SELECT TenantId, AccountId AS ParentId FROM Client.Contact WHERE ContactId = @ResourceId AND IsDeleted = 0;"
            };
            using var clientConnection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
            return await clientConnection.QuerySingleOrDefaultAsync<CrmResourceOwner>(new CommandDefinition(clientSql, new { ResourceId = resourceId }, cancellationToken: cancellationToken));
        }
        var submissionSql = BuildSubmissionOwnershipSql(kind);
        if (submissionSql is not null)
        {
            using var submissionConnection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
            return await submissionConnection.QuerySingleOrDefaultAsync<CrmResourceOwner>(new CommandDefinition(submissionSql, new { ResourceId = resourceId }, cancellationToken: cancellationToken));
        }
        var (table, key, parent) = kind switch
        {
            CrmResourceKind.Lead => ("Lead", "LeadId", (string?)null),
            CrmResourceKind.LeadContact => ("LeadContact", "ContactId", "Lead"),
            CrmResourceKind.LeadInterestLine => ("LeadInterestLine", "InterestLineId", "Lead"),
            CrmResourceKind.LeadCommunication => ("LeadCommunication", "CommunicationId", "Lead"),
            CrmResourceKind.LeadCampaignEnrollment => ("LeadCampaignEnrollment", "EnrollmentId", "Lead"),
            CrmResourceKind.LeadDocument => ("LeadDocument", "DocumentId", "Lead"),
            CrmResourceKind.LeadScoringRule => ("LeadScoringRule", "ScoringRuleId", null),
            CrmResourceKind.LeadEngagementFactor => ("LeadEngagementFactor", "EngagementFactorId", null),
            CrmResourceKind.Opportunity => ("Opportunity", "OpportunityId", null),
            CrmResourceKind.OpportunityLine => ("OpportunityLine", "OpportunityLineId", "Opportunity"),
            CrmResourceKind.OpportunityActivity => ("OpportunityActivity", "ActivityId", "Opportunity"),
            CrmResourceKind.OpportunitySubmission => ("OpportunitySubmission", "SubmissionId", "Opportunity"),
            CrmResourceKind.OpportunityCompetitor => ("OpportunityCompetitor", "CompetitorId", "Opportunity"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        // Identifiers come only from the closed resource map, never from request text.
        var parentProjection = parent is null ? "CAST(NULL AS uniqueidentifier)" : $"resource.{parent}Id";
        var parentJoin = parent is null ? string.Empty : $"JOIN CRM.{parent} parent ON parent.{parent}Id = resource.{parent}Id AND parent.TenantId = resource.TenantId AND parent.IsDeleted = 0";
        var sql = $"SELECT resource.TenantId, {parentProjection} AS ParentId FROM CRM.{table} resource {parentJoin} WHERE resource.{key} = @ResourceId AND resource.IsDeleted = 0;";
        using var connection = await connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<CrmResourceOwner>(new CommandDefinition(sql, new { ResourceId = resourceId }, cancellationToken: cancellationToken));
    }

    private static string? BuildPolicyOwnershipSql(CrmResourceKind kind)
    {
        if (kind == CrmResourceKind.RenewalCase)
            return "SELECT resource.TenantId, resource.PolicyId AS ParentId FROM Renewal.RetentionCase resource LEFT JOIN Submissions.BoundPolicy parent ON parent.PolicyId = resource.PolicyId AND parent.TenantId = resource.TenantId AND parent.IsDeleted = 0 WHERE resource.RetentionCaseId = @ResourceId AND resource.IsDeleted = 0 AND (resource.PolicyId IS NULL OR parent.PolicyId IS NOT NULL);";
        if (kind == CrmResourceKind.RenewalOffer)
            return "SELECT resource.TenantId, resource.RetentionCaseId AS ParentId FROM Renewal.RetentionOffer resource JOIN Renewal.RetentionCase parent ON parent.RetentionCaseId = resource.RetentionCaseId AND parent.TenantId = resource.TenantId AND parent.IsDeleted = 0 WHERE resource.RetentionOfferId = @ResourceId AND resource.IsDeleted = 0;";
        if (kind == CrmResourceKind.ComplianceDocument)
            return "SELECT TenantId, CAST(NULL AS uniqueidentifier) AS ParentId FROM Compliance.PolicyDocument WHERE PolicyDocumentId = @ResourceId AND IsDeleted = 0;";
        if (kind == CrmResourceKind.ComplianceAudience)
            return "SELECT parent.TenantId, resource.PolicyDocumentId AS ParentId FROM Compliance.PolicyAudience resource JOIN Compliance.PolicyDocument parent ON parent.PolicyDocumentId = resource.PolicyDocumentId AND parent.TenantId = resource.TenantId AND parent.IsDeleted = 0 WHERE resource.AudienceId = @ResourceId AND resource.IsDeleted = 0;";
        if (kind == CrmResourceKind.CertificateHolder)
            return "SELECT TenantId, CAST(NULL AS uniqueidentifier) AS ParentId FROM Policy.CertificateHolder WHERE CertificateHolderId = @ResourceId AND IsDeleted = 0;";
        var (table, key, checkParent) = kind switch
        {
            CrmResourceKind.PolicyCancellation => ("PolicyCancellation", "CancellationId", false),
            CrmResourceKind.PolicyNonRenewal => ("NonRenewal", "NonRenewalId", false),
            CrmResourceKind.PolicyCheck => ("PolicyCheck", "PolicyCheckId", false),
            CrmResourceKind.PolicyCheckItem => ("PolicyCheckItem", "PolicyCheckItemId", true),
            CrmResourceKind.PolicyCheckDiscrepancy => ("PolicyCheckDiscrepancy", "PolicyCheckDiscrepancyId", true),
            CrmResourceKind.PolicyTransaction => ("PolicyTransaction", "PolicyTransactionId", false),
            CrmResourceKind.PolicyTerm => ("PolicyTerm", "PolicyTermId", false),
            CrmResourceKind.PolicyCertificate => ("PolicyCertificate", "CertificateId", false),
            _ => ((string?)null, (string?)null, false)
        };
        if (table is null) return null;
        return checkParent
            ? $"SELECT resource.TenantId, resource.PolicyCheckId AS ParentId FROM Policy.{table} resource JOIN Policy.PolicyCheck parent ON parent.PolicyCheckId = resource.PolicyCheckId AND parent.TenantId = resource.TenantId AND parent.IsDeleted = 0 WHERE resource.{key} = @ResourceId AND resource.IsDeleted = 0;"
            : $"SELECT resource.TenantId, resource.PolicyId AS ParentId FROM Policy.{table} resource LEFT JOIN Submissions.BoundPolicy parent ON parent.PolicyId = resource.PolicyId AND parent.TenantId = resource.TenantId AND parent.IsDeleted = 0 WHERE resource.{key} = @ResourceId AND resource.IsDeleted = 0 AND (resource.PolicyId IS NULL OR parent.PolicyId IS NOT NULL);";
    }

    private static string? BuildSubmissionOwnershipSql(CrmResourceKind kind)
    {
        if (kind == CrmResourceKind.SubmissionBindApproval)
            return """
SELECT resource.TenantId, resource.PolicyBindTransactionId AS ParentId
FROM Submissions.BindApproval resource
JOIN Submissions.PolicyBindTransaction bindRequest ON bindRequest.PolicyBindTransactionId = resource.PolicyBindTransactionId
    AND bindRequest.TenantId = resource.TenantId AND bindRequest.IsDeleted = 0
LEFT JOIN Submissions.Submission parent ON parent.SubmissionId = bindRequest.SubmissionId
    AND parent.TenantId = bindRequest.TenantId AND parent.IsDeleted = 0
WHERE resource.BindApprovalId = @ResourceId AND resource.IsDeleted = 0
    AND (bindRequest.SubmissionId IS NULL OR parent.SubmissionId IS NOT NULL);
""";

        var (table, key, hasParent, hasTenant) = kind switch
        {
            CrmResourceKind.Submission => ("Submission", "SubmissionId", false, true),
            CrmResourceKind.SubmissionMarket => ("SubmissionMarket", "SubmissionMarketId", true, true),
            CrmResourceKind.SubmissionQuote => ("Quote", "QuoteId", true, false),
            CrmResourceKind.SubmissionIntakeQuestion => ("SubmissionIntakeQuestion", "IntakeQuestionId", true, true),
            CrmResourceKind.SubmissionProposal => ("Proposal", "ProposalId", true, true),
            CrmResourceKind.SubmissionQuoteRequest => ("QuoteRequest", "QuoteRequestId", true, true),
            CrmResourceKind.SubmissionBindRequest => ("PolicyBindTransaction", "PolicyBindTransactionId", true, true),
            CrmResourceKind.SubmissionReadinessRequirement => ("SubmissionReadinessRequirement", "ReadinessRequirementId", false, true),
            CrmResourceKind.SubmissionPolicy => ("BoundPolicy", "PolicyId", true, true),
            CrmResourceKind.SubmissionProposalDispatch => ("ProposalDeliveryDispatch", "ProposalDeliveryDispatchId", true, true),
            CrmResourceKind.SubmissionProposalProvider => ("ProposalDeliveryProvider", "ProposalDeliveryProviderId", false, true),
            CrmResourceKind.SubmissionProposalReview => ("ProposalReview", "ProposalReviewId", true, true),
            CrmResourceKind.SubmissionCustomerAuthorization => ("CustomerAuthorization", "CustomerAuthorizationId", true, true),
            _ => ((string?)null, (string?)null, false, false)
        };
        if (table is null) return null;

        var tenant = hasTenant ? "resource.TenantId" : "parent.TenantId";
        var parentProjection = hasParent ? "resource.SubmissionId" : "CAST(NULL AS uniqueidentifier)";
        var parentJoin = hasParent
            ? $"LEFT JOIN Submissions.Submission parent ON parent.SubmissionId = resource.SubmissionId AND parent.IsDeleted = 0{(hasTenant ? " AND parent.TenantId = resource.TenantId" : string.Empty)}"
            : string.Empty;
        var parentGuard = hasParent ? " AND (resource.SubmissionId IS NULL OR parent.SubmissionId IS NOT NULL)" : string.Empty;
        return $"SELECT {tenant} AS TenantId, {parentProjection} AS ParentId FROM Submissions.{table} resource {parentJoin} WHERE resource.{key} = @ResourceId AND resource.IsDeleted = 0{parentGuard};";
    }
}
