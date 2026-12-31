using System.Net;
using System.Net.Http.Json;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Web.Services;
using Xunit;

namespace Ams.Application.Tests;

public sealed class DocumentRegisterPagingTests
{
    [Fact]
    public async Task Register_LoadsEachServerPageAndDeduplicatesDocuments()
    {
        var first = new DocumentDto { DocumentId = Guid.NewGuid() };
        var second = new DocumentDto { DocumentId = Guid.NewGuid() };
        var handler = new PagedHandler(first, second);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://test.local/") };

        var documents = await new ApiClient(http).LoadDocumentRegisterAsync(Guid.NewGuid());

        Assert.Equal(new[] { first.DocumentId, second.DocumentId }, documents.Select(row => row.DocumentId));
        Assert.Collection(handler.Queries, query => Assert.Contains("pageNumber=1", query), query => Assert.Contains("pageNumber=2", query));
    }

    private sealed class PagedHandler(DocumentDto first, DocumentDto second) : HttpMessageHandler
    {
        public List<string> Queries { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Queries.Add(request.RequestUri!.Query);
            var page = new PagedResult<DocumentDto>
            {
                Items = Queries.Count == 1 ? [first] : [first, second],
                PageNumber = Queries.Count,
                PageSize = 2,
                TotalCount = 3
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(page) });
        }
    }
}
