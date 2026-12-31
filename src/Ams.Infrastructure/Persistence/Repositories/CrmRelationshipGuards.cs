namespace Ams.Infrastructure.Persistence.Repositories;

internal static class CrmRelationshipGuards
{
    internal const string Account = @"
IF EXISTS(SELECT 1 FROM Client.AccountActivity WITH(HOLDLOCK) WHERE TenantId=@TenantId AND AccountId IN (SELECT Id FROM @Targets) AND IsDeleted=0)
 THROW 53442,'Account still has linked activities.',1;
IF EXISTS(SELECT 1 FROM Client.Account WITH(HOLDLOCK) WHERE TenantId=@TenantId AND ParentAccountId IN (SELECT Id FROM @Targets) AND IsDeleted=0)
 OR EXISTS(SELECT 1 FROM Client.Contact WITH(HOLDLOCK) WHERE TenantId=@TenantId AND AccountId IN (SELECT Id FROM @Targets) AND IsDeleted=0)
 OR EXISTS(SELECT 1 FROM Client.AccountContact WITH(HOLDLOCK) WHERE TenantId=@TenantId AND AccountId IN (SELECT Id FROM @Targets) AND IsActive=1 AND IsDeleted=0)
 OR EXISTS(SELECT 1 FROM CRM.Lead WITH(HOLDLOCK) WHERE TenantId=@TenantId AND AccountId IN (SELECT Id FROM @Targets) AND IsDeleted=0)
 OR EXISTS(SELECT 1 FROM CRM.LeadConversion WITH(HOLDLOCK) WHERE TenantId=@TenantId AND AccountId IN (SELECT Id FROM @Targets) AND IsDeleted=0)
 OR EXISTS(SELECT 1 FROM CRM.Opportunity WITH(HOLDLOCK) WHERE TenantId=@TenantId AND AccountId IN (SELECT Id FROM @Targets) AND IsDeleted=0)
 OR EXISTS(SELECT 1 FROM Submissions.Submission WITH(HOLDLOCK) WHERE TenantId=@TenantId AND AccountId IN (SELECT Id FROM @Targets) AND IsDeleted=0)
 OR EXISTS(SELECT 1 FROM Submissions.BoundPolicy WITH(HOLDLOCK) WHERE TenantId=@TenantId AND AccountId IN (SELECT Id FROM @Targets) AND IsDeleted=0)
 THROW 53442,'Account still has linked CRM, submission or policy records. Review relationships first.',1;
";

    internal const string Contact = @"
IF EXISTS(SELECT 1 FROM Submissions.ProposalRecipient WITH(HOLDLOCK) WHERE TenantId=@TenantId AND ContactId IN(SELECT Id FROM @Targets) AND IsDeleted=0) THROW 53443,'Contact is a proposal recipient.',1;
IF EXISTS(SELECT 1 FROM Client.Contact WITH(HOLDLOCK) WHERE TenantId=@TenantId AND ParentContactId IN (SELECT Id FROM @Targets) AND IsDeleted=0)
 OR EXISTS(SELECT 1 FROM Client.AccountContact WITH(HOLDLOCK) WHERE TenantId=@TenantId AND ContactId IN (SELECT Id FROM @Targets) AND IsActive=1 AND IsDeleted=0)
 OR EXISTS(SELECT 1 FROM CRM.Opportunity WITH(HOLDLOCK) WHERE TenantId=@TenantId AND PrimaryContactId IN (SELECT Id FROM @Targets) AND IsDeleted=0)
 OR EXISTS(SELECT 1 FROM CRM.LeadConversion WITH(HOLDLOCK) WHERE TenantId=@TenantId AND ContactId IN (SELECT Id FROM @Targets) AND IsDeleted=0)
 THROW 53443,'Contact still has linked contacts, accounts, opportunities or conversions. Review relationships first.',1;
";
}
