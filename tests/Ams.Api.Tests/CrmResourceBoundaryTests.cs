using System.Reflection;
using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Api.Filters;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Leads;
using Ams.Application.Features.Opportunities;
using Ams.Application.Features.Submissions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Xunit;

namespace Ams.Api.Tests;

public sealed class CrmResourceBoundaryTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Theory]
    [InlineData("Leads", CrmResourceKind.Lead)]
    [InlineData("Opportunities", CrmResourceKind.Opportunity)]
    [InlineData("Submissions", CrmResourceKind.Submission)]
    [InlineData("Contacts", CrmResourceKind.Contact)]
    [InlineData("AccountNotes", CrmResourceKind.AccountNote)]
    [InlineData("PolicyCancellations", CrmResourceKind.PolicyCancellation)]
    [InlineData("NonRenewals", CrmResourceKind.PolicyNonRenewal)]
    [InlineData("PolicyChecks", CrmResourceKind.PolicyCheck)]
    [InlineData("Compliance", CrmResourceKind.ComplianceDocument)]
    [InlineData("RenewalRetention", CrmResourceKind.RenewalCase)]
    public async Task ForeignRoot_IsRejectedEvenForTenantAdministrator(string controller, CrmResourceKind kind)
    {
        var id = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(kind, id)] = new(Guid.NewGuid(), null);
        var context = Context(controller, new() { ["id"] = id }, administrator: true);
        Assert.False(await ExecuteAsync(repository, context));
        Assert.IsType<NotFoundResult>(context.Result);
    }

    [Fact]
    public async Task ComplianceAudience_RequiresMatchingDocument()
    {
        var documentId = Guid.NewGuid();
        var audienceId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.ComplianceDocument, documentId)] = new(TenantId, null);
        repository.Items[(CrmResourceKind.ComplianceAudience, audienceId)] = new(TenantId, Guid.NewGuid());
        var context = Context("Compliance", new() { ["id"] = documentId, ["audienceId"] = audienceId });
        Assert.False(await ExecuteAsync(repository, context));
    }

    [Fact]
    public async Task ComplianceSummary_UsesAuthenticatedTenantWhenOmitted()
    {
        var context = Context("Compliance", new() { ["tenantId"] = null });
        Assert.True(await ExecuteAsync(new Owners(), context));
        Assert.Equal(TenantId, context.ActionArguments["tenantId"]);
    }

    [Fact]
    public async Task RenewalActivity_RejectsForeignCase()
    {
        var caseId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.RenewalCase, caseId)] = new(Guid.NewGuid(), null);
        var context = Context("RenewalRetention", new() { ["request"] = new Ams.Application.Features.RenewalRetention.CreateRenewalRetentionActivityRequest { RetentionCaseId = caseId } });
        Assert.False(await ExecuteAsync(repository, context));
        Assert.IsType<NotFoundResult>(context.Result);
    }

    [Fact]
    public async Task RenewalOfferStatus_RejectsForeignOffer()
    {
        var id = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.RenewalOffer, id)] = new(Guid.NewGuid(), Guid.NewGuid());
        var context = Context("RenewalRetention", new() { ["id"] = id });
        context.HttpContext.Request.Path = $"/api/renewal-retention/offers/{id}/status";
        Assert.False(await ExecuteAsync(repository, context));
        Assert.IsType<NotFoundResult>(context.Result);
    }

    [Fact]
    public async Task Acknowledge_RequiresAuthenticatedActor()
    {
        var controller = new ComplianceController(null!, null!)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext() }
        };
        Assert.IsType<ForbidResult>(await controller.Acknowledge(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task Acknowledge_RejectsForeignDocumentBeforeWriting()
    {
        var id = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.ComplianceDocument, id)] = new(Guid.NewGuid(), null);
        var context = Context("Compliance", new() { ["id"] = id });
        Assert.False(await ExecuteAsync(repository, context));
        Assert.IsType<NotFoundResult>(context.Result);
    }

    [Fact]
    public async Task CertificateWorkflow_RejectsForeignCertificate()
    {
        var id = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.PolicyCertificate, id)] = new(Guid.NewGuid(), null);
        var context = Context("CertificateWorkflow", new() { ["certificateId"] = id });
        Assert.False(await ExecuteAsync(repository, context));
    }

    [Fact]
    public async Task CertificateWorkspace_RequiresPolicyPermission()
    {
        var controller = new CertificateWorkflowController(null!) { ControllerContext = new() { HttpContext = Http() } };
        Assert.IsType<ForbidResult>(await controller.GetWorkspace(TenantId, CancellationToken.None));
    }

    [Fact]
    public async Task PolicyCheckItem_RejectsWrongBodyParent()
    {
        var checkId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.PolicyCheck, checkId)] = new(TenantId, null);
        repository.Items[(CrmResourceKind.PolicyCheckItem, itemId)] = new(TenantId, Guid.NewGuid());
        var request = new Ams.Application.Features.PolicyChecks.AddPolicyCheckDiscrepancyRequest
        {
            TenantId = TenantId, PolicyCheckId = checkId, PolicyCheckItemId = itemId
        };

        var context = Context("PolicyChecks", new() { ["request"] = request });

        Assert.False(await ExecuteAsync(repository, context));
        Assert.IsType<NotFoundResult>(context.Result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PolicyLifecycleTerm_RequiresMatchingPolicy(bool matching)
    {
        var policyId = Guid.NewGuid();
        var termId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.SubmissionPolicy, policyId)] = new(TenantId, null);
        repository.Items[(CrmResourceKind.PolicyTerm, termId)] = new(TenantId, matching ? policyId : Guid.NewGuid());
        var request = new Ams.Application.Features.PolicyLifecycle.CreatePolicyLifecycleTransactionRequest
        {
            TenantId = TenantId, PolicyId = policyId, PolicyTermId = termId
        };
        var context = Context("PolicyLifecycle", new() { ["request"] = request });

        Assert.Equal(matching, await ExecuteAsync(repository, context));
    }

    [Fact]
    public async Task PolicyCheckCreate_ReplacesForgedActor()
    {
        var service = DispatchProxy.Create<IPolicyCheckService, PolicyCheckProxy>();
        var actor = Guid.NewGuid();
        var http = Http();
        ((ClaimsIdentity)http.User.Identity!).AddClaim(new(ClaimTypes.NameIdentifier, actor.ToString()));
        var controller = new PolicyChecksController(service) { ControllerContext = new() { HttpContext = http } };
        var request = new Ams.Application.Features.PolicyChecks.CreatePolicyCheckRequest { TenantId = TenantId, CreatedByUserId = Guid.NewGuid() };

        await controller.Create(request, CancellationToken.None);

        Assert.Equal(actor, request.CreatedByUserId);
    }

    [Fact]
    public async Task MissingRecord_IsNotDisclosed()
    {
        var context = Context("Leads", new() { ["id"] = Guid.NewGuid() });
        Assert.False(await ExecuteAsync(new Owners(), context));
        Assert.IsType<NotFoundResult>(context.Result);
    }

    [Fact]
    public async Task OwnedRoot_AllowsAction()
    {
        var id = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.Lead, id)] = new(TenantId, null);
        var context = Context("Leads", new() { ["id"] = id });
        Assert.True(await ExecuteAsync(repository, context));
        Assert.Null(context.Result);
    }

    [Fact]
    public async Task ChildFromDifferentLead_IsRejectedWithinSameTenant()
    {
        var leadId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.Lead, leadId)] = new(TenantId, null);
        repository.Items[(CrmResourceKind.LeadContact, contactId)] = new(TenantId, Guid.NewGuid());
        var context = Context("Leads", new() { ["leadId"] = leadId, ["contactId"] = contactId });
        Assert.False(await ExecuteAsync(repository, context));
        Assert.IsType<NotFoundResult>(context.Result);
    }

    [Fact]
    public async Task ChildWithoutParentRoute_StillRequiresTenantOwnership()
    {
        var id = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.OpportunitySubmission, id)] = new(Guid.NewGuid(), Guid.NewGuid());
        var context = Context("Opportunities", new() { ["submissionId"] = id });
        Assert.False(await ExecuteAsync(repository, context));
        Assert.IsType<NotFoundResult>(context.Result);
    }

    [Fact]
    public async Task UpsertBody_CannotSelectAnotherOpportunitysLine()
    {
        var id = Guid.NewGuid();
        var lineId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.Opportunity, id)] = new(TenantId, null);
        repository.Items[(CrmResourceKind.OpportunityLine, lineId)] = new(TenantId, Guid.NewGuid());
        var context = Context("Opportunities", new() { ["id"] = id, ["request"] = new UpsertOpportunityLineRequest { OpportunityLineId = lineId } });
        Assert.False(await ExecuteAsync(repository, context));
        Assert.IsType<NotFoundResult>(context.Result);
    }

    [Fact]
    public async Task SameTenantAndParentChild_AllowsAction()
    {
        var id = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.Lead, id)] = new(TenantId, null);
        repository.Items[(CrmResourceKind.LeadContact, contactId)] = new(TenantId, id);
        var context = Context("Leads", new() { ["leadId"] = id, ["contactId"] = contactId });
        Assert.True(await ExecuteAsync(repository, context));
    }

    [Fact]
    public async Task MissingIdentity_IsUnauthorized()
    {
        var context = Context("Leads", []);
        context.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
        Assert.False(await ExecuteAsync(new Owners(), context));
        Assert.IsType<UnauthorizedResult>(context.Result);
    }

    [Fact]
    public async Task NonCrmController_IsUnaffected()
        => Assert.True(await ExecuteAsync(new Owners(), Context("Other", new() { ["id"] = Guid.NewGuid() })));

    [Theory]
    [InlineData(CrmResourceKind.SubmissionQuote, "quoteId")]
    [InlineData(CrmResourceKind.SubmissionMarket, "marketId")]
    [InlineData(CrmResourceKind.SubmissionMarket, "submissionMarketId")]
    [InlineData(CrmResourceKind.SubmissionIntakeQuestion, "intakeQuestionId")]
    public async Task SubmissionChild_RequiresMatchingParent(CrmResourceKind kind, string argument)
    {
        var id = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.Submission, id)] = new(TenantId, null);
        repository.Items[(kind, childId)] = new(TenantId, Guid.NewGuid());
        var context = Context("Submissions", new() { ["id"] = id, [argument] = childId });
        Assert.False(await ExecuteAsync(repository, context));
        Assert.IsType<NotFoundResult>(context.Result);
    }

    [Theory]
    [InlineData(CrmResourceKind.SubmissionProposal, "proposalId")]
    [InlineData(CrmResourceKind.SubmissionBindRequest, "bindRequestId")]
    [InlineData(CrmResourceKind.SubmissionPolicy, "policyId")]
    [InlineData(CrmResourceKind.SubmissionProposalDispatch, "dispatchId")]
    [InlineData(CrmResourceKind.SubmissionProposalReview, "reviewId")]
    [InlineData(CrmResourceKind.SubmissionReadinessRequirement, "requirementId")]
    [InlineData(CrmResourceKind.SubmissionProposalProvider, "providerId")]
    [InlineData(CrmResourceKind.Opportunity, "opportunityId")]
    public async Task SubmissionStandaloneRoute_RejectsForeignTenant(CrmResourceKind kind, string argument)
    {
        var childId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(kind, childId)] = new(Guid.NewGuid(), null);
        var context = Context("Submissions", new() { [argument] = childId });
        Assert.False(await ExecuteAsync(repository, context));
        Assert.IsType<NotFoundResult>(context.Result);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SubmissionQuoteBody_RequiresTenantAndParent(bool sameTenant, bool sameParent)
    {
        var id = Guid.NewGuid();
        var quoteId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.Submission, id)] = new(TenantId, null);
        repository.Items[(CrmResourceKind.SubmissionQuote, quoteId)] = new(sameTenant ? TenantId : Guid.NewGuid(), sameParent ? id : Guid.NewGuid());
        var context = Context("Submissions", new() { ["id"] = id, ["request"] = new SelectSubmissionQuoteRequest(TenantId, quoteId, true, "Accepted", null) });
        Assert.Equal(sameTenant && sameParent, await ExecuteAsync(repository, context));
    }

    [Fact]
    public async Task SubmissionQuoteCollection_RejectsSingleWrongParent()
    {
        var id = Guid.NewGuid();
        var quoteId = Guid.NewGuid();
        var otherQuoteId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.Submission, id)] = new(TenantId, null);
        repository.Items[(CrmResourceKind.SubmissionQuote, quoteId)] = new(TenantId, id);
        repository.Items[(CrmResourceKind.SubmissionQuote, otherQuoteId)] = new(TenantId, Guid.NewGuid());
        var context = Context("Submissions", new() { ["id"] = id, ["request"] = new QuoteSelection([quoteId, otherQuoteId]) });
        Assert.False(await ExecuteAsync(repository, context));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BindApproval_UsesBindRequestRatherThanSubmissionParent(bool sameParent)
    {
        var bindId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.SubmissionBindRequest, bindId)] = new(TenantId, Guid.NewGuid());
        repository.Items[(CrmResourceKind.SubmissionBindApproval, approvalId)] = new(TenantId, sameParent ? bindId : Guid.NewGuid());
        var context = Context("Submissions", new() { ["bindRequestId"] = bindId, ["approvalId"] = approvalId });
        Assert.Equal(sameParent, await ExecuteAsync(repository, context));
    }

    [Fact]
    public async Task NestedResourceWithMissingParent_FailsClosed()
    {
        var id = Guid.NewGuid();
        var quoteId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.Submission, id)] = new(TenantId, null);
        repository.Items[(CrmResourceKind.SubmissionQuote, quoteId)] = new(TenantId, null);
        Assert.False(await ExecuteAsync(repository, Context("Submissions", new() { ["id"] = id, ["quoteId"] = quoteId })));
    }

    [Fact]
    public async Task TenantOwnedStandaloneBindRequest_AllowsAction()
    {
        var bindId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.SubmissionBindRequest, bindId)] = new(TenantId, null);
        Assert.True(await ExecuteAsync(repository, Context("Submissions", new() { ["bindRequestId"] = bindId })));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContactAccountRoute_RequiresOwnedAccount(bool owned)
    {
        var accountId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.Account, accountId)] = new(owned ? TenantId : Guid.NewGuid(), null);
        Assert.Equal(owned, await ExecuteAsync(repository, Context("Contacts", new() { ["accountId"] = accountId })));
    }

    [Fact]
    public async Task ContactCreation_RejectsForeignAccountBeforeHandler()
    {
        var accountId = Guid.NewGuid();
        var repository = new Owners();
        repository.Items[(CrmResourceKind.Account, accountId)] = new(Guid.NewGuid(), null);
        var request = new Ams.Application.Features.Contacts.CreateContactRequest { TenantId = TenantId, AccountId = accountId };
        Assert.False(await ExecuteAsync(repository, Context("Contacts", new() { ["request"] = request })));
    }

    [Fact]
    public void OpportunitySearch_HasRootGetRoute()
    {
        var method = typeof(OpportunitiesController).GetMethod(nameof(OpportunitiesController.Search))!;
        Assert.Null(method.GetCustomAttribute<HttpGetAttribute>()!.Template);
    }

    private sealed record QuoteSelection(Guid[] QuoteIds);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task QuoteUpdate_RequiresMatchingSubmissionBeforeMutation(bool found, bool matchingParent)
    {
        var service = DispatchProxy.Create<ISubmissionService, SubmissionProxy>();
        var proxy = (SubmissionProxy)(object)service;
        var submissionId = Guid.NewGuid();
        var quoteId = Guid.NewGuid();
        proxy.Quote = found ? new QuoteComparisonDto { QuoteId = quoteId, SubmissionId = matchingParent ? submissionId : Guid.NewGuid() } : null;
        var controller = new SubmissionsController(service, null!) { ControllerContext = new() { HttpContext = Http() } };
        var request = new UpdateSubmissionQuoteRequest(TenantId, "Received", 1000m, null, null, null, null, null, null, null, null, null, null, null, null, null, DateTime.UtcNow.AddDays(10), null);
        var result = await controller.UpdateQuote(submissionId, quoteId, request, CancellationToken.None);
        Assert.Equal(found && matchingParent, proxy.Updated);
        if (found && matchingParent) Assert.IsType<NoContentResult>(result);
        else Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task QuoteActions_ReplaceForgedActors()
    {
        var service = DispatchProxy.Create<ISubmissionService, SubmissionProxy>();
        var proxy = (SubmissionProxy)(object)service;
        var actor = Guid.NewGuid();
        var submissionId = Guid.NewGuid();
        var quoteId = Guid.NewGuid();
        proxy.Quote = new QuoteComparisonDto { QuoteId = quoteId, SubmissionId = submissionId };
        var http = Http();
        ((ClaimsIdentity)http.User.Identity!).AddClaim(new(ClaimTypes.NameIdentifier, actor.ToString()));
        var controller = new SubmissionsController(service, null!) { ControllerContext = new() { HttpContext = http } };
        var update = new UpdateSubmissionQuoteRequest(TenantId, "Received", 1000m, null, null, null, null, null, null, null, null, null, null, null, null, null, DateTime.UtcNow.AddDays(10), Guid.NewGuid());

        await controller.UpdateQuote(submissionId, quoteId, update, CancellationToken.None);
        await controller.SelectQuote(submissionId, new SelectSubmissionQuoteRequest(TenantId, quoteId, true, null, Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(actor, proxy.UpdateRequest!.ModifiedByUserId);
        Assert.Equal(actor, proxy.UpdateRequest.ReceivedByUserId);
        Assert.Equal(actor, proxy.SelectionRequest!.SelectedByUserId);
    }

    [Fact]
    public async Task BindApprovalRequest_RejectsMissingAuthenticatedActor()
    {
        var service = DispatchProxy.Create<ISubmissionService, SubmissionProxy>();
        var controller = new SubmissionsController(service, null!) { ControllerContext = new() { HttpContext = Http() } };

        var result = await controller.RequestBindApproval(Guid.NewGuid(),
            new RequestBindApprovalRequest(TenantId, "Review", null, Guid.NewGuid()), CancellationToken.None);

        Assert.IsType<ForbidResult>(result);
    }

    [Fact]
    public async Task LeadConversion_ReplacesForgedActor()
    {
        var service = DispatchProxy.Create<ILeadService, LeadProxy>();
        var actor = Guid.NewGuid();
        var http = Http();
        ((ClaimsIdentity)http.User.Identity!).AddClaim(new(ClaimTypes.NameIdentifier, actor.ToString()));
        var controller = new LeadsController(service, null!) { ControllerContext = new() { HttpContext = http } };
        var request = new ConvertLeadRequest { TenantId = TenantId, ConvertedByUserId = Guid.NewGuid() };
        await controller.Convert(Guid.NewGuid(), request, CancellationToken.None);
        Assert.Equal(actor, request.ConvertedByUserId);
    }

    private static DefaultHttpContext Http(bool administrator = false)
    {
        var claims = new List<Claim> { new("tenant_id", TenantId.ToString()) };
        if (administrator) claims.Add(new(ClaimTypes.Role, "TENANT_ADMIN"));
        return new() { User = new(new ClaimsIdentity(claims, "Test")) };
    }

    private static ActionExecutingContext Context(string controller, Dictionary<string, object?> arguments, bool administrator = false)
        => new(new ActionContext(Http(administrator), new RouteData(), new ControllerActionDescriptor { ControllerName = controller }), [], arguments, new object());

    private static async Task<bool> ExecuteAsync(Owners repository, ActionExecutingContext context)
    {
        var called = false;
        await new CrmResourceBoundaryActionFilter(repository).OnActionExecutionAsync(context, () =>
        {
            called = true;
            return Task.FromResult(new ActionExecutedContext(context, [], context.Controller));
        });
        return called;
    }

    private sealed class Owners : ICrmResourceAccessRepository
    {
        public Dictionary<(CrmResourceKind, Guid), CrmResourceOwner> Items { get; } = [];
        public Task<CrmResourceOwner?> GetOwnerAsync(CrmResourceKind kind, Guid resourceId, CancellationToken cancellationToken = default)
            => Task.FromResult(Items.GetValueOrDefault((kind, resourceId)));
    }

    public class SubmissionProxy : DispatchProxy
    {
        public QuoteComparisonDto? Quote { get; set; }
        public UpdateSubmissionQuoteRequest? UpdateRequest { get; private set; }
        public SelectSubmissionQuoteRequest? SelectionRequest { get; private set; }
        public bool Updated { get; private set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == nameof(ISubmissionService.GetQuoteByIdAsync)) return Task.FromResult(Quote);
            if (method?.Name == nameof(ISubmissionService.UpdateQuoteAsync)) { Updated = true; UpdateRequest = (UpdateSubmissionQuoteRequest)args![1]!; return Task.CompletedTask; }
            if (method?.Name == nameof(ISubmissionService.SelectQuoteAsync)) { SelectionRequest = (SelectSubmissionQuoteRequest)args![1]!; return Task.CompletedTask; }
            throw new NotSupportedException(method?.Name);
        }
    }

    public class PolicyCheckProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
            => method?.Name == nameof(IPolicyCheckService.CreateAsync) ? Task.FromResult(Guid.NewGuid()) : throw new NotSupportedException(method?.Name);
    }

    public class LeadProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
            => method?.Name == nameof(ILeadService.ConvertAsync) ? Task.FromResult(new LeadConversionResultDto()) : throw new NotSupportedException(method?.Name);
    }
}
