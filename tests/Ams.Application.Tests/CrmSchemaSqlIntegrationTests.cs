using System.Data;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.Leads;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Ams.Application.Tests;

public sealed class CrmSchemaSqlIntegrationTests
{
    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task LeadStatusResolution_UsesActiveLeadCatalogAndRejectsOtherCategories()
    {
        await using var connection = new SqlConnection(SqlIntegrationConnection.GetRequired());
        await connection.OpenAsync();
        var statuses = (await connection.QueryAsync<(int Id, string Code)>(@"
SELECT sc.StatusCodeId AS Id, sc.StatusCode AS Code
FROM Master.StatusCode sc JOIN Master.StatusCategory category ON category.StatusCategoryId = sc.StatusCategoryId
WHERE category.CategoryCode = N'LEAD' AND sc.IsActive = 1;")).ToList();
        Assert.NotEmpty(statuses);
        foreach (var status in statuses)
        {
            Assert.Equal(status.Id, await LeadRepository.ResolveLeadStatusIdAsync(connection, null, status.Code, null, CancellationToken.None));
            Assert.Equal(status.Id, await LeadRepository.ResolveLeadStatusIdAsync(connection, null, null, status.Id, CancellationToken.None));
        }
        var otherId = await connection.QueryFirstAsync<int>(@"
SELECT sc.StatusCodeId FROM Master.StatusCode sc JOIN Master.StatusCategory category ON category.StatusCategoryId = sc.StatusCategoryId
WHERE category.CategoryCode <> N'LEAD' AND sc.IsActive = 1 ORDER BY sc.StatusCodeId;");
        await Assert.ThrowsAsync<InvalidOperationException>(() => LeadRepository.ResolveLeadStatusIdAsync(connection, null, null, otherId, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => LeadRepository.ResolveLeadStatusIdAsync(connection, null, "UNCONFIGURED_TEST_STAGE", null, CancellationToken.None));
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task LeadPhoneCompliance_InvalidStoredPhonesDoNotHideValidContacts()
    {
        var factory = new ConnectionFactory();
        var repository = new LeadRepository(factory);
        using var connection = await factory.CreateOpenConnectionAsync();
        var tenantId = await connection.QueryFirstAsync<Guid>("SELECT TOP (1) TenantId FROM Core.Tenant WHERE IsDeleted = 0 ORDER BY TenantId;");
        var leadId = Guid.NewGuid();
        var validContactId = Guid.NewGuid();
        var invalidContactId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var phone = $"+1555{System.Security.Cryptography.RandomNumberGenerator.GetInt32(10_000_000):D7}";
        var ids = new { tenantId, leadId, validContactId, invalidContactId, profileId, phone, leadNumber = $"TEST-{leadId:N}" };

        try
        {
            await connection.ExecuteAsync("""
INSERT INTO CRM.Lead (LeadId, TenantId, LeadNumber, FirstName, LastName, Phone, StatusCodeId)
VALUES (@leadId, @tenantId, @leadNumber, N'Test', N'Lead', N'123', (
    SELECT TOP (1) sc.StatusCodeId FROM Master.StatusCode sc
    JOIN Master.StatusCategory category ON category.StatusCategoryId = sc.StatusCategoryId
    WHERE category.CategoryCode = N'LEAD' AND sc.IsActive = 1 ORDER BY sc.StatusCodeId));
INSERT INTO CRM.LeadContact (ContactId, TenantId, LeadId, FirstName, LastName, Phone)
VALUES (@validContactId, @tenantId, @leadId, N'Valid', N'Contact', @phone),
       (@invalidContactId, @tenantId, @leadId, N'Invalid', N'Contact', N'456');
INSERT INTO CRM.PhoneComplianceProfile (PhoneComplianceProfileId, TenantId, NormalizedPhoneNumber, DisplayPhoneNumber)
VALUES (@profileId, @tenantId, @phone, @phone);
INSERT INTO CRM.PhoneEntityLink (TenantId, PhoneComplianceProfileId, EntityTypeCode, EntityId)
VALUES (@tenantId, @profileId, N'Lead', @leadId),
       (@tenantId, @profileId, N'LeadContact', @invalidContactId);
""", ids);

            var item = Assert.Single(await repository.GetPhoneComplianceAsync(leadId));
            Assert.Equal(validContactId, item.LeadContactId);
            Assert.Equal(profileId, item.PhoneComplianceProfileId);
            Assert.Equal(phone, item.NormalizedPhoneNumber);
            Assert.False(item.IsCallAllowed);
            Assert.False(item.IsSmsAllowed);
            Assert.Equal(2, await connection.ExecuteScalarAsync<int>("""
SELECT COUNT(*) FROM CRM.PhoneEntityLink
WHERE TenantId = @tenantId AND EntityId IN (@leadId, @invalidContactId) AND IsDeleted = 1;
""", ids));
            Assert.Equal("123", await connection.ExecuteScalarAsync<string>("SELECT Phone FROM CRM.Lead WHERE LeadId = @leadId;", ids));

            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.EvaluatePhoneContactAsync(new EvaluatePhoneContactRequest
            {
                TenantId = tenantId,
                LeadId = leadId,
                PhoneNumber = "123"
            }));
        }
        finally
        {
            await connection.ExecuteAsync("""
DELETE FROM CRM.PhoneEntityLink WHERE TenantId = @tenantId AND EntityId IN (@leadId, @validContactId, @invalidContactId);
DELETE FROM CRM.PhoneComplianceProfile WHERE TenantId = @tenantId AND PhoneComplianceProfileId = @profileId;
DELETE FROM CRM.LeadContact WHERE TenantId = @tenantId AND ContactId IN (@validContactId, @invalidContactId);
DELETE FROM CRM.Lead WHERE TenantId = @tenantId AND LeadId = @leadId;
""", ids);
        }
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task ResourceOwnershipQueries_MatchActualSchemaAndReturnTenantAndParent()
    {
        var factory = new ConnectionFactory();
        var repository = new CrmResourceAccessRepository(factory);
        foreach (var kind in Enum.GetValues<CrmResourceKind>())
            Assert.Null(await repository.GetOwnerAsync(kind, Guid.NewGuid()));

        using var connection = await factory.CreateOpenConnectionAsync();
        var lead = await connection.QueryFirstOrDefaultAsync<LeadIdentity>("SELECT TOP(1) LeadId, TenantId FROM CRM.Lead WHERE IsDeleted = 0 ORDER BY CreatedDateUtc;");
        if (lead is not null)
        {
            var owner = await repository.GetOwnerAsync(CrmResourceKind.Lead, lead.LeadId);
            Assert.NotNull(owner);
            Assert.Equal(lead.TenantId, owner.TenantId);
            Assert.Null(owner.ParentId);
        }
        var contact = await connection.QueryFirstOrDefaultAsync<ContactIdentity>(@"
SELECT TOP(1) c.ContactId, c.LeadId, c.TenantId FROM CRM.LeadContact c
JOIN CRM.Lead l ON l.LeadId = c.LeadId AND l.TenantId = c.TenantId AND l.IsDeleted = 0
WHERE c.IsDeleted = 0 ORDER BY c.CreatedDateUtc;");
        if (contact is not null)
        {
            var owner = await repository.GetOwnerAsync(CrmResourceKind.LeadContact, contact.ContactId);
            Assert.NotNull(owner);
            Assert.Equal(contact.TenantId, owner.TenantId);
            Assert.Equal(contact.LeadId, owner.ParentId);
        }
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task SubmissionOwnership_DerivesQuoteTenantAndUsesBindApprovalParent()
    {
        var factory = new ConnectionFactory();
        var repository = new CrmResourceAccessRepository(factory);
        using var connection = await factory.CreateOpenConnectionAsync();
        var samples = await connection.QueryAsync<ResourceIdentity>("""
SELECT TOP(1) q.QuoteId AS Id, s.TenantId, q.SubmissionId AS ParentId, 'SubmissionQuote' AS Kind
FROM Submissions.Quote q
JOIN Submissions.Submission s ON s.SubmissionId = q.SubmissionId AND s.IsDeleted = 0
WHERE q.IsDeleted = 0
UNION ALL
SELECT TOP(1) a.BindApprovalId, a.TenantId, a.PolicyBindTransactionId, 'SubmissionBindApproval'
FROM Submissions.BindApproval a
JOIN Submissions.PolicyBindTransaction b ON b.PolicyBindTransactionId = a.PolicyBindTransactionId AND b.TenantId = a.TenantId AND b.IsDeleted = 0
LEFT JOIN Submissions.Submission s ON s.SubmissionId = b.SubmissionId AND s.TenantId = b.TenantId AND s.IsDeleted = 0
WHERE a.IsDeleted = 0 AND (b.SubmissionId IS NULL OR s.SubmissionId IS NOT NULL);
""");
        foreach (var sample in samples)
        {
            var owner = await repository.GetOwnerAsync(Enum.Parse<CrmResourceKind>(sample.Kind), sample.Id);
            Assert.NotNull(owner);
            Assert.Equal(sample.TenantId, owner.TenantId);
            Assert.Equal(sample.ParentId, owner.ParentId);
        }
    }

    [SqlIntegrationFact]
    [Trait("Category", "SqlIntegration")]
    public async Task AccountContacts_ReturnDirectAndActiveLinkedContactsWithoutDuplicates()
    {
        var factory = new ConnectionFactory();
        using var connection = await factory.CreateOpenConnectionAsync();
        var accountIds = await connection.QueryAsync<Guid>("SELECT TOP(3) AccountId FROM Client.Account WHERE IsDeleted = 0 ORDER BY CreatedDateUtc;");
        var repository = new AccountRepository(factory);
        foreach (var accountId in accountIds)
        {
            var expected = await connection.QueryAsync<Guid>("""
SELECT c.ContactId FROM Client.Contact c
JOIN Client.Account a ON a.AccountId = @AccountId AND a.TenantId = c.TenantId AND a.IsDeleted = 0
WHERE c.IsDeleted = 0 AND (c.AccountId = @AccountId OR EXISTS (
 SELECT 1 FROM Client.AccountContact link WHERE link.AccountId = @AccountId AND link.ContactId = c.ContactId
 AND link.TenantId = c.TenantId AND link.IsDeleted = 0 AND link.IsActive = 1));
""", new { AccountId = accountId });
            var actual = await repository.GetContactsByAccountIdAsync(accountId);
            Assert.Equal(expected.Order(), actual.Select(item => item.ContactId).Order());
            Assert.Equal(actual.Count, actual.Select(item => item.ContactId).Distinct().Count());
        }
    }

    private sealed class ResourceIdentity
    {
        public Guid Id { get; set; }
        public Guid TenantId { get; set; }
        public Guid? ParentId { get; set; }
        public string Kind { get; set; } = string.Empty;
    }

    private sealed class ConnectionFactory : ISqlConnectionFactory
    {
        public async Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default)
        {
            var connection = new SqlConnection(SqlIntegrationConnection.GetRequired());
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
    }

    private sealed class LeadIdentity
    {
        public Guid LeadId { get; set; }
        public Guid TenantId { get; set; }
    }

    private sealed class ContactIdentity
    {
        public Guid ContactId { get; set; }
        public Guid LeadId { get; set; }
        public Guid TenantId { get; set; }
    }
}
