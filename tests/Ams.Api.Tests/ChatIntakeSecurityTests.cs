using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.ChatIntake;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class ChatIntakeSecurityTests
{
    private static readonly string[] ReadPermissions = ["ACCOUNT_VIEW", "OPPORTUNITY_VIEW", "SUBMISSION_VIEW", "POLICY_VIEW"];
    [Fact]
    public async Task DocumentLinks_RequireDocumentReadAndUpdatePermission()
    {
        Assert.False(ChatIntakeAccess.CanLinkDocuments(User("DMS.DOCUMENTS.READ")));
        Assert.False(ChatIntakeAccess.CanLinkDocuments(User("DMS.DOCUMENTS.UPDATE")));
        Assert.True(ChatIntakeAccess.CanLinkDocuments(User("DMS.DOCUMENTS.READ", "DMS.DOCUMENTS.UPDATE")));
        var service = new ContactDraftService { Facts = new() { DocumentIds = [Guid.NewGuid()] } };
        var controller = new ChatIntakeController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = User(ReadPermissions) } }
        };
        Assert.IsType<ForbidResult>(await controller.Create(Guid.NewGuid(), new ChatIntakeCreateRequest(1, Guid.NewGuid()), CancellationToken.None));
        Assert.False(service.CreateCalled);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AssignmentAndTasks_ReadOnlyAccessCannotExecute(bool assignment)
    {
        var service = new ContactDraftService
        {
            Facts = assignment ? new() { ProducerName = "Requested producer" } : new() { FollowUpTasks = [new() { Title = "Requested task" }] }
        };
        var controller = new ChatIntakeController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = User(ReadPermissions) } }
        };
        Assert.IsType<ForbidResult>(await controller.Create(Guid.NewGuid(), new ChatIntakeCreateRequest(1, Guid.NewGuid()), CancellationToken.None));
        Assert.False(service.CreateCalled);
    }

    [Fact]
    public async Task NewContact_ReadOnlyAccountAccessCannotExecuteCreation()
    {
        var service = new ContactDraftService();
        var controller = new ChatIntakeController(service)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = User(ReadPermissions) }
            }
        };
        var result = await controller.Create(Guid.NewGuid(), new ChatIntakeCreateRequest(1, Guid.NewGuid()), CancellationToken.None);
        Assert.IsType<ForbidResult>(result);
        Assert.False(service.CreateCalled);
    }

    [Theory]
    [InlineData("ACCOUNT_VIEW")]
    [InlineData("OPPORTUNITY_VIEW")]
    [InlineData("SUBMISSION_VIEW")]
    [InlineData("POLICY_VIEW")]
    public void CandidateAccess_RequiresEveryRecordDomain(string missing)
    {
        var user = User(ReadPermissions.Where(permission => permission != missing).ToArray());
        Assert.False(ChatIntakeAccess.CanReadRecords(user));
    }

    [Fact]
    public void CandidateAccess_RequiresTenantEvenForAdministrator()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "TENANT_ADMIN")], "Test"));
        Assert.False(ChatIntakeAccess.CanReadRecords(user));
        Assert.True(ChatIntakeAccess.CanReadRecords(User(ReadPermissions)));
    }

    [Fact]
    public void Creation_UsesConfiguredManagementPermissions()
    {
        Assert.False(ChatIntakeAccess.CanCreateAccount(User(ReadPermissions)));
        Assert.False(ChatIntakeAccess.CanCreateOpportunity(User(ReadPermissions)));
        Assert.True(ChatIntakeAccess.CanCreateAccount(User("CRM.ACCOUNTS.MANAGE")));
        Assert.True(ChatIntakeAccess.CanCreateOpportunity(User("CRM.OPPORTUNITIES.MANAGE")));
    }

    [Fact]
    public void Controller_ProtectsAllDraftsAndRequiresPromoteForCreation()
    {
        Assert.NotEmpty(typeof(ChatIntakeController).GetCustomAttributes(typeof(ChatIntakeRecordAccessAttribute), true));
        var method = typeof(ChatIntakeController).GetMethod(nameof(ChatIntakeController.Create))!;
        Assert.Contains(method.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>(),
            attribute => attribute.Policy == DocumentIntakePolicies.Promote);
    }

    private static ClaimsPrincipal User(params string[] permissions)
        => new(new ClaimsIdentity(permissions.Select(permission => new Claim("permission", permission))
            .Append(new Claim("tenant_id", Guid.NewGuid().ToString()))
            .Append(new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())), "Test"));

    private sealed class ContactDraftService : IChatIntakeService
    {
        public ChatIntakeFacts Facts { get; set; } = new() { NewContact = new() { FirstName = "Juan", LastName = "Sanchez" } };
        public bool CreateCalled { get; private set; }
        public Task<ChatIntakeDraft?> GetAsync(Guid tenantId, Guid userId, Guid id, CancellationToken ct = default)
            => Task.FromResult<ChatIntakeDraft?>(new() { Facts = Facts });
        public Task<ChatIntakeCreated> CreateAsync(Guid tenantId, Guid userId, Guid id, ChatIntakeCreateRequest request, CancellationToken ct = default)
        {
            CreateCalled = true;
            throw new InvalidOperationException("Creation must not execute for a read-only contact request.");
        }
        public Task<IReadOnlyList<ChatIntakeOption>> GetOptionsAsync(Guid tenantId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ChatIntakeModelOption>> GetModelsAsync(Guid tenantId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ChatIntakeDraft>> ListAsync(Guid tenantId, Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ChatIntakeDraft> StartAsync(Guid tenantId, Guid userId, ChatIntakeStartRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ChatIntakeDraft> AnalyzeAsync(Guid tenantId, Guid userId, Guid id, ChatIntakeAnalyzeRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ChatIntakeDraft> UpdateAsync(Guid tenantId, Guid userId, Guid id, ChatIntakeDecisions request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DispatchWorkflowsAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
