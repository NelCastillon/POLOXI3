using System.Net;
using System.Net.Http.Json;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Web.Services;
using Xunit;

namespace Ams.Application.Tests;

public sealed class PolicyCatalogPagingTests
{
    [Fact]
    public async Task PolicyRegister_UsesServerPageSizeAndDeduplicatesAcrossPages()
    {
        var first = new PolicyRegisterDto { PolicyId = Guid.NewGuid() };
        var second = new PolicyRegisterDto { PolicyId = Guid.NewGuid() };
        var third = new PolicyRegisterDto { PolicyId = Guid.NewGuid() };
        var handler = new PagedHandler(
            new PagedResult<PolicyRegisterDto> { Items = [first, second], PageNumber = 1, PageSize = 2, TotalCount = 4 },
            new PagedResult<PolicyRegisterDto> { Items = [second, third], PageNumber = 2, PageSize = 2, TotalCount = 4 });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://test.local/") };

        var rows = await new ApiClient(http).LoadPolicyRegisterAsync(Guid.NewGuid());

        Assert.Equal(new[] { first.PolicyId, second.PolicyId, third.PolicyId }, rows.Select(x => x.PolicyId));
        Assert.Collection(handler.Queries, query => Assert.Contains("pageNumber=1", query), query => Assert.Contains("pageNumber=2", query));
    }

    [Fact]
    public async Task Certificates_RejectRepeatedPageInsteadOfPublishingPartialResults()
    {
        var row = new PolicyCertificateDto { CertificateId = Guid.NewGuid() };
        var page = new PagedResult<PolicyCertificateDto> { Items = [row], PageNumber = 1, PageSize = 1, TotalCount = 2 };
        var handler = new PagedHandler(page, page);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://test.local/") };

        await Assert.ThrowsAsync<InvalidOperationException>(() => new ApiClient(http).LoadPolicyCertificatesAsync(Guid.NewGuid()));
        Assert.Equal(2, handler.Queries.Count);
    }

    [Fact]
    public async Task PolicyUsers_LoadsAssignmentsBeyondFirstPage()
    {
        var first = new UserDto { UserId = Guid.NewGuid() };
        var second = new UserDto { UserId = Guid.NewGuid() };
        var handler = new PagedHandler(
            new PagedResult<UserDto> { Items = [first], PageNumber = 1, PageSize = 1, TotalCount = 2 },
            new PagedResult<UserDto> { Items = [second], PageNumber = 2, PageSize = 1, TotalCount = 2 });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://test.local/") };
        var users = await new ApiClient(http).LoadPolicyUsersAsync(Guid.NewGuid());
        Assert.Equal(new[] { first.UserId, second.UserId }, users.Select(x => x.UserId));
        Assert.Contains("pageNumber=2", handler.Queries[1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CoverageTypes_RejectEmptyOrRepeatedFinalPage(bool empty)
    {
        var item = new CoverageTypeDto { CoverageTypeId = Guid.NewGuid() };
        var handler = new PagedHandler(
            new PagedResult<CoverageTypeDto> { Items = [item], PageNumber = 1, PageSize = 1, TotalCount = 2 },
            new PagedResult<CoverageTypeDto> { Items = empty ? [] : [item], PageNumber = 2, PageSize = 1, TotalCount = 2 });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://test.local/") };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ApiClient(http).LoadPolicyCoverageTypesAsync(Guid.NewGuid()));
    }

    private sealed class PagedHandler(params object[] pages) : HttpMessageHandler
    {
        public List<string> Queries { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var page = pages[Queries.Count];
            Queries.Add(request.RequestUri!.Query);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(page, page.GetType()) });
        }
    }
}
