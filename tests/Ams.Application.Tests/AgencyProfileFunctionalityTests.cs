using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Ams.Application;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Agency;
using Xunit;

namespace Ams.Application.Tests;

public sealed class AgencyProfileFunctionalityTests
{
    [Fact]
    public void OperationalKpisShowRealRecordsAndUserDetails()
    {
        var page = ReadPage();
        foreach (var key in new[] { "users", "branches", "carriers" })
            Assert.Contains($"ShowTab(\"{key}\")", page);
        Assert.Contains("Api.SearchUsersAsync(_tenantId", page);
        Assert.Contains("/iam/users/{user.UserId}", page);
        Assert.Contains("Api.SearchBranchesAsync(_tenantId", page);
        Assert.Contains("Api.SearchCarriersAsync(_tenantId", page);
        Assert.DoesNotContain("Api.GetStaffAsync", page);
        Assert.DoesNotContain("new(\"contact\", \"Staff\"", page);
        Assert.DoesNotContain("new(\"legal\", \"Branches\"", page);
        Assert.DoesNotContain("EntityTypeOptions =", page);
        Assert.Contains("navigator.clipboard.writeText", page);
        Assert.Contains("Copy failed: {ex.Message}", page);
        Assert.Contains("LoadSectionAsync(\"Users\"", page);
        Assert.Contains("added.Count == 0", page);
    }

    [Theory]
    [InlineData("Phone", "123456789012345678901")]
    [InlineData("PostalCode", "12345678901")]
    [InlineData("Npn", "Unsupported")]
    [InlineData("AddressLine2", "Unsupported")]
    [InlineData("Email", "invalid-email")]
    [InlineData("DomicileState", "Different state")]
    public async Task ProfileRejectsSchemaMismatchBeforePersistence(string property, string value)
    {
        var request = ValidRequest();
        var args = typeof(UpdateAgencyProfileRequest).GetConstructors().Single().GetParameters()
            .Select(p => p.Name == property ? value : typeof(UpdateAgencyProfileRequest).GetProperty(p.Name!)!.GetValue(request)).ToArray();
        var changed = (UpdateAgencyProfileRequest)Activator.CreateInstance(typeof(UpdateAgencyProfileRequest), args)!;
        var repository = DispatchProxy.Create<IAgencyProfileRepository, RecordingRepository>();
        await Assert.ThrowsAsync<ValidationException>(() => new AgencyProfileService(repository).UpdateAsync(Guid.NewGuid(), changed));
        Assert.False(((RecordingRepository)(object)repository).Updated);
    }

    [Fact]
    public async Task ValidExistingProfileCanBeSaved()
    {
        var repository = DispatchProxy.Create<IAgencyProfileRepository, RecordingRepository>();
        await new AgencyProfileService(repository).UpdateAsync(Guid.NewGuid(), ValidRequest());
        Assert.True(((RecordingRepository)(object)repository).Updated);
    }

    private static UpdateAgencyProfileRequest ValidRequest() => new("Agency", null, null, null, null, null, "CA", "555-0100", "contact@example.com", null, "Address", null, "City", "CA", "90210", null, null, null, null, null, "en-US", "USD", "UTC");

    private static string ReadPage()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        return File.ReadAllText(Path.Combine(root, "src/Ams.Web/Components/Pages/Agency/AgencyProfile.razor"));
    }

    public class RecordingRepository : DispatchProxy
    {
        public bool Updated { get; private set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IAgencyProfileRepository.UpdateAsync)) throw new NotSupportedException();
            Updated = true;
            return Task.CompletedTask;
        }
    }
}
