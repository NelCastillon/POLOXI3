using System.ComponentModel.DataAnnotations;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Leads;
using Xunit;

namespace Ams.Application.Tests;

public sealed class CrmLifecycleTests
{
    [Theory]
    [InlineData("New", "NEW")]
    [InlineData(" Contacted ", "WORKING")]
    [InlineData("Lost", "DISQUALIFIED")]
    [InlineData("Closed", "DISQUALIFIED")]
    [InlineData("Won", "CONVERTED")]
    [InlineData("Qualified", "QUALIFIED")]
    [InlineData("Custom configured stage", "CUSTOM CONFIGURED STAGE")]
    [InlineData(" ", null)]
    [InlineData(null, null)]
    public void StageMapping_UsesCodesNotDatabaseOrdinals(string? stage, string? expected)
        => Assert.Equal(expected, LeadStatusCode.FromStage(stage));

    [Theory]
    [InlineData(false, "CONVERTED", "New", "This lead is already converted.")]
    [InlineData(false, "WORKING", "Won", "This lead is already converted.")]
    [InlineData(true, "WORKING", "New", "This lead is already converted.")]
    [InlineData(false, "DISQUALIFIED", "Qualified", "Reopen this disqualified lead before converting it.")]
    [InlineData(false, "WORKING", "Lost", "Reopen this disqualified lead before converting it.")]
    [InlineData(false, "QUALIFIED", "Qualified", null)]
    public void ConversionEligibility_UsesBothPersistedStateAndHistory(bool hasConversion, string status, string stage, string? expected)
    {
        var lead = new LeadDto { HasConversion = hasConversion, WorkflowStatusCode = status, NurturingStageCode = stage };

        Assert.Equal(expected, lead.ConversionBlockedReason);
    }

    [Fact]
    public void AssignmentUpdate_PreservesIdentityInterestRevenueQualificationAndLinks()
    {
        var lead = new LeadDto
        {
            LeadId = Guid.NewGuid(), TenantId = Guid.NewGuid(), AccountId = Guid.NewGuid(),
            AccountName = "Test account", LeadTypeCode = "Commercial", FirstName = "Test", LastName = "Contact",
            Email = "test@example.com", Phone = "(212) 555-0100", InterestedService = "Property coverage",
            AnnualRevenue = 2500000m, EstimatedPremium = 14000m, Score = 61, PriorityCode = "Configured priority",
            SourceCode = "Configured source", NurturingStageCode = "Qualified", QualifiedDate = new DateTime(2026, 1, 2),
            AssignedToUserId = Guid.NewGuid(), StatusCode = 12345
        };
        var owner = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var request = LeadWorkflowUpdate.Create(lead, owner, null, actor);

        Assert.Equal(lead.LeadId, request.LeadId);
        Assert.Equal(lead.AccountId, request.AccountId);
        Assert.Equal(lead.AccountName, request.AccountName);
        Assert.Equal(lead.LeadTypeCode, request.LeadTypeCode);
        Assert.Equal(lead.FirstName, request.FirstName);
        Assert.Equal(lead.LastName, request.LastName);
        Assert.Equal(lead.Email, request.Email);
        Assert.Equal(lead.Phone, request.Phone);
        Assert.Equal(lead.InterestedService, request.InterestedService);
        Assert.Equal(lead.AnnualRevenue, request.AnnualRevenue);
        Assert.NotEqual(lead.EstimatedPremium, request.AnnualRevenue);
        Assert.Equal(lead.Score, request.Score);
        Assert.Equal(lead.PriorityCode, request.PriorityCode);
        Assert.Equal(lead.SourceCode, request.SourceCode);
        Assert.Equal(lead.NurturingStageCode, request.NurturingStageCode);
        Assert.Equal(lead.QualifiedDate, request.QualifiedDate);
        Assert.Equal(owner, request.AssignedToUserId);
        Assert.Equal(actor, request.UpdatedByUserId);
        Assert.Null(request.StatusCode);
    }

    [Fact]
    public void WorkflowUpdate_ChangesStageAndAllowsExplicitUnassignmentWithoutInventingValues()
    {
        var lead = new LeadDto { AssignedToUserId = Guid.NewGuid(), NurturingStageCode = "New" };
        var request = LeadWorkflowUpdate.Create(lead, null, "Lost", null);
        Assert.Equal("Lost", request.NurturingStageCode);
        Assert.Null(request.AssignedToUserId);
        Assert.Null(request.InterestedService);
        Assert.Null(request.AnnualRevenue);
        Assert.Null(request.QualifiedDate);
        Assert.Null(request.StatusCode);
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(201, false)]
    public void InterestedServiceValidation_MatchesLiveDatabaseLength(int length, bool valid)
    {
        foreach (var model in new object[] { new CreateLeadRequest(), new UpdateLeadRequest() })
        {
            var context = new ValidationContext(model) { MemberName = "InterestedService" };
            Assert.Equal(valid, Validator.TryValidateProperty(new string('x', length), context, []));
        }
    }
}
