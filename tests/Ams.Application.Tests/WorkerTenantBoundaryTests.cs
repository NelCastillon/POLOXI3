using Xunit;

namespace Ams.Application.Tests;

public sealed class WorkerTenantBoundaryTests
{
    [Theory]
    [InlineData("SubmitToMarketDispatchWorkerService.cs", "d.TenantId")]
    [InlineData("ApiRatingConnectorWorkerService.cs", "t.TenantId")]
    [InlineData("PolicyGenerationWorkerService.cs", "Submissions.PolicyGenerationRequest.TenantId")]
    [InlineData("ProposalDeliveryWorkerService.cs", "dispatch.TenantId")]
    public void SubmissionClaims_RequireActiveOwningTenant(string file, string tenantColumn)
    {
        var source = ReadWorker(file);
        Assert.Contains($"AND EXISTS (SELECT 1 FROM Core.Tenant tenant WHERE tenant.TenantId = {tenantColumn} AND tenant.IsActive = 1 AND tenant.IsDeleted = 0 AND tenant.StatusCode = N'Active')", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ApiRating_OnlyLoadsActiveTenantOwnedConnector()
    {
        Assert.Contains("c.TenantId = t.TenantId AND c.IsActive = 1 AND c.IsDeleted = 0", ReadWorker("ApiRatingConnectorWorkerService.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void ProposalPackage_UsesTenantOwnedSubmissionForQuotesAndProvider()
    {
        var source = ReadWorker("ProposalDeliveryWorkerService.cs");
        Assert.Contains("quoteSubmission.SubmissionId = q.SubmissionId AND quoteSubmission.TenantId = dispatch.TenantId AND quoteSubmission.SubmissionId = dispatch.SubmissionId AND quoteSubmission.IsDeleted = 0", source, StringComparison.Ordinal);
        var providerJoin = "ON provider.ProposalDeliveryProviderId = dispatch.ProposalDeliveryProviderId\n AND provider.TenantId = dispatch.TenantId\n AND provider.IsActive = 1\n AND provider.IsDeleted = 0";
        Assert.Contains(providerJoin, source.Replace("\r\n", "\n"), StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\bq\.TenantId\b", source);
    }

    [Fact]
    public void RatingClaims_RequireOriginalRequestAndNeverInventDelivery()
    {
        var rating = ReadWorker("ApiRatingConnectorWorkerService.cs");
        Assert.DoesNotContain("INSERT INTO Submissions.QuoteRequest",rating);
        Assert.Contains("r.RequestVersion=h.RequestVersion",rating);
        Assert.Contains("qr.CarrierId=t.CarrierId",rating);
        Assert.Contains("'$.quoteRequestId'",rating);
        var dispatch = ReadWorker("SubmitToMarketDispatchWorkerService.cs");
        Assert.DoesNotContain("sandbox-confirmation",dispatch);
        Assert.DoesNotContain("THEN N'Delivered'",dispatch);
    }

    private static string ReadWorker(string file)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        return File.ReadAllText(Path.Combine(root, "Ams.Worker", "Submissions", file));
    }
}
