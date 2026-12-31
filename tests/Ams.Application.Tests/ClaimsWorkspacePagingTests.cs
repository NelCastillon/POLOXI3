using System.Net;
using System.Net.Http.Json;
using Ams.Application.Common.Dtos;
using Ams.Web.Services;
using Xunit;

namespace Ams.Application.Tests;

public sealed class ClaimsWorkspacePagingTests
{
    [Fact]
    public async Task LoadsAllPagesInsteadOfReturningOnlyTheFirstPage()
    {
        using var handler = new ClaimsPagesHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://ams.test/") };

        var rows = await new ApiClient(http).GetClaimsWorkspaceRowsAsync(Guid.NewGuid());

        Assert.Equal(251, rows.Count);
        Assert.Equal(2, handler.Requests);
    }

    [Fact]
    public async Task RejectsIncompleteResultsInsteadOfReportingPartialTotals()
    {
        using var handler = new ClaimsPagesHandler(incomplete: true);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://ams.test/") };

        await Assert.ThrowsAsync<InvalidOperationException>(() => new ApiClient(http).GetClaimsWorkspaceRowsAsync(Guid.NewGuid()));
    }

    private sealed class ClaimsPagesHandler(bool incomplete = false) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Contains($"pageNumber={Requests}&pageSize=250", request.RequestUri!.Query);
            var items = Enumerable.Range(0, Requests == 1 ? 250 : incomplete ? 0 : 1)
                .Select(_ => new ClaimDto { ClaimId = Guid.NewGuid() }).ToArray();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { Items = items, TotalCount = 251, PageNumber = Requests, PageSize = 250 })
            });
        }
    }
}
