using System.ComponentModel.DataAnnotations;
using Ams.Application.Features.PolicyLifecycle;
using Xunit;

namespace Ams.Application.Tests;

public sealed class PolicyScheduleImportTests
{
    [Theory]
    [InlineData("csv", "LocationNumber,AddressLine1,City,StateProvince,PostalCode,CountryCode\n1,\"Verified, address\",City,State,12345,US")]
    [InlineData("json", "[{\"LocationNumber\":\"1\",\"AddressLine1\":\"Verified, address\",\"City\":\"City\",\"StateProvince\":\"State\",\"PostalCode\":\"12345\",\"CountryCode\":\"US\"}]")]
    public void Parse_PreviewsVerifiedRowsWithoutPersisting(string format, string content)
    {
        var request = Request(format, content);
        var row = Assert.IsType<PolicyLocationRecord>(Assert.Single(PolicyScheduleImport.Parse(request)));
        Assert.Equal("Verified, address", row.AddressLine1);
        Assert.Equal(request.TenantId, row.TenantId);
        Assert.Equal(request.SourceDocumentId, row.SourceDocumentId);
        Assert.False(request.ConfirmVerifiedSource);
    }

    [Theory]
    [InlineData("json", "[{\"unknown\":1}]")]
    [InlineData("csv", "LocationNumber,LocationNumber\n1,1")]
    [InlineData("csv", "Unknown\n1")]
    [InlineData("json", "[]")]
    [InlineData("xml", "invalid")]
    public void Parse_RejectsInvalidFormatsAndColumns(string format, string content)
        => Assert.Throws<ValidationException>(() => PolicyScheduleImport.Parse(Request(format, content)));

    private static PolicyScheduleImportRequest Request(string format, string content)
        => new() { TenantId = Guid.NewGuid(), PolicyId = Guid.NewGuid(), SourceDocumentId = Guid.NewGuid(), SourceReference = "Verified test source", Format = format, Content = content };
}
