using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Ams.Application.Features.Tenants;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Services;
using Dapper;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class TenantOnboardingLifecycleTests
{
    [Fact]
    public void SubmissionRequiresRealIdentityWithinDatabaseLimits()
    {
        var request = new SubmitTenantOnboardingRequest { AgencyName = "Agency", AdministratorName = "Admin", AdministratorEmail = "admin@example.com" };
        Validator.ValidateObject(request, new(request), true);
        request.AdministratorEmail = "not-an-email";
        Assert.Throws<ValidationException>(() => Validator.ValidateObject(request, new(request), true));
        request.AdministratorEmail = "admin@example.com";
        request.AgencyName = new string('A', 201);
        Assert.Throws<ValidationException>(() => Validator.ValidateObject(request, new(request), true));
    }

    [Fact]
    public void VerificationPageUsesPremiumBrandingAndVisibleCodeValidation()
    {
        var page = Read("src/Ams.Web/Components/Pages/TenantSignupVerify.razor");
        Assert.Contains("src=\"/image/AgencyBinder.png\"", page);
        Assert.DoesNotContain("<AppPageHeader", page);
        Assert.Contains("verify-workspace", page);
        Assert.Contains("<ValidationMessage For=\"() => _form.Token\" class=\"text-danger\" />", page);
        Assert.Contains("if (!_editContext.Validate()) return", page);
        Assert.Contains("RegularExpression(\"^[A-Fa-f0-9]+$\"", page);
        Assert.Contains("aria-invalid=\"@HasCodeErrors\"", page);
        Assert.Contains("no tenant access has been granted", page);
        Assert.Contains("This does not resend the previous code", page);
        var css = Read("src/Ams.Web/Components/Pages/TenantSignupVerify.razor.css");
        Assert.Contains("var(--surface-card", css);
        Assert.Contains("min-height: 100dvh", css);
        Assert.Contains("@media (max-width: 540px)", css);
        Assert.DoesNotContain("!important", css);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void SignupShowsActionableErrorsForMissingFields(string value)
    {
        var results = new List<ValidationResult>();
        var request = new SubmitTenantOnboardingRequest { AgencyName = value, AdministratorName = value, AdministratorEmail = value };
        Assert.False(Validator.TryValidateObject(request, new(request), results, true));
        Assert.Contains(results, r => r.ErrorMessage == "Enter your agency name.");
        Assert.Contains(results, r => r.ErrorMessage == "Enter the administrator's full name.");
        Assert.Contains(results, r => r.ErrorMessage == "Enter the administrator's email address.");
    }

    [Fact]
    public void PremiumSignupHasAccessibleVisibleValidationAndRealNextSteps()
    {
        var page = Read("src/Ams.Web/Components/Pages/TenantSignup.razor");
        Assert.DoesNotContain("<AppPageHeader", page);
        Assert.Contains("signup-workspace", page);
        Assert.Contains("signup-journey", page);
        Assert.Contains("src=\"/image/AgencyBinder.png\"", page);
        Assert.Contains("<h1 id=\"signup-title\">Agency onboarding</h1>", page);
        Assert.DoesNotContain("Your agency.<br />", page);
        Assert.DoesNotContain("signup-brand-icon", page);
        Assert.Contains("_invalidSubmit = !_editContext.Validate()", page);
        foreach (var field in new[] { "AgencyName", "AdministratorName", "AdministratorEmail" })
            Assert.Contains($"<ValidationMessage For=\"() => _form.{field}\" class=\"text-danger\" />", page);
        Assert.Contains("aria-invalid=", page);
        Assert.Contains("<fieldset class=\"signup-fields\" disabled=\"@_saving\">", page);
        Assert.Contains("Verification email queued", page);
        Assert.Contains("This request does not create an active agency", page);
        var css = Read("src/Ams.Web/Components/Pages/TenantSignup.razor.css");
        Assert.Contains("var(--surface-card", css);
        Assert.Contains("@media (max-width: 540px)", css);
        Assert.Contains(".signup-logo-plate img", css);
        Assert.Contains("min-height: 100dvh", css);
        Assert.Contains("gap: 14px; min-width: 0", css);
        Assert.DoesNotContain("overflow: hidden", css);
        Assert.DoesNotContain("transform: scale", css);
        Assert.Contains("grid-template-columns: minmax(0, .9fr) minmax(0, 1.1fr)", css);
        Assert.DoesNotContain("3.5vw, 64px", css);
        Assert.DoesNotContain("!important", css);
    }

    [Fact]
    public void VerificationDigestDoesNotExposeCode()
    {
        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var hash = TenantOnboardingService.HashToken(code);
        Assert.Equal(32, hash.Length);
        Assert.Equal(hash, TenantOnboardingService.HashToken(code));
        Assert.NotEqual(hash, TenantOnboardingService.HashToken(Convert.ToHexString(RandomNumberGenerator.GetBytes(32))));
    }

    [Fact]
    public void VerificationCannotBeCapturedByGenericAuditOrUrl()
    {
        Assert.Contains("\"TenantOnboarding\"", Read("src/Ams.Api/Filters/EntityAuditActionFilter.cs"));
        var source = Read("src/Ams.Infrastructure/Services/TenantOnboardingService.cs");
        Assert.DoesNotContain("#token=", source);
        Assert.DoesNotContain("?token=", source);
        Assert.Contains("VerifiedDateUtc IS NULL", source);
        Assert.Contains("VerificationExpiresDateUtc>SYSUTCDATETIME()", source);
        Assert.Contains("StatusCode=N'PendingApproval' AND VerifiedDateUtc IS NOT NULL", source);
        var verification = source[source.IndexOf("public async Task<bool> VerifyAsync", StringComparison.Ordinal)..source.IndexOf("public async Task<IReadOnlyList<TenantOnboardingRequestDto>>", StringComparison.Ordinal)];
        Assert.DoesNotContain("INSERT Core.Tenant(", verification);
        Assert.Contains("N'Provisioning',0,@Actor", source);
        Assert.DoesNotContain("INSERT IAM.", source);
    }

    [OnboardingSqlFact]
    public async Task SqlLifecycle_VerificationAndReviewAreSingleUseAndCreateInactiveRegistryOnly()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = Environment.GetEnvironmentVariable("AMS_ONBOARDING_TEST_SQL")! }));
        var transactions = new PromotionTransaction(factory);
        var service = new TenantOnboardingService(factory, transactions, null!);
        using var connection = await factory.CreateOpenConnectionAsync();
        var owner = await connection.ExecuteScalarAsync<Guid>("SELECT TOP(1) TenantId FROM Core.Tenant WHERE IsDeleted=0 ORDER BY CreatedDateUtc");
        var id = Guid.NewGuid();
        var expiredId = Guid.NewGuid();
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var expiredToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await Assert.ThrowsAsync<RollbackTestException>(() => transactions.ExecuteAsync(owner, id, async () =>
        {
            using var cn = await factory.CreateOpenConnectionAsync();
            var before = await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Core.Tenant");
            const string insert = "INSERT Core.TenantOnboardingRequest(RequestId,TenantId,AgencyName,AdministratorName,AdministratorEmail,StatusCode,VerificationHash,VerificationExpiresDateUtc,CreatedDateUtc,IsDeleted) VALUES(@Id,@Owner,N'Rollback lifecycle test',N'Test',N'rollback@example.invalid',N'PendingVerification',@Hash,DATEADD(minute,@Minutes,SYSUTCDATETIME()),SYSUTCDATETIME(),0)";
            await cn.ExecuteAsync(insert, new { Id = id, Owner = owner, Hash = TenantOnboardingService.HashToken(token), Minutes = 30 });
            await cn.ExecuteAsync(insert, new { Id = expiredId, Owner = owner, Hash = TenantOnboardingService.HashToken(expiredToken), Minutes = -1 });
            Assert.False(await service.VerifyAsync(expiredToken, CancellationToken.None));
            Assert.False(await service.VerifyAsync("invalid", CancellationToken.None));
            await Assert.ThrowsAsync<ValidationException>(() => service.ReviewAsync(id, new(true, "Cannot approve before verification"), Guid.NewGuid(), CancellationToken.None));
            Assert.True(await service.VerifyAsync(token.ToLowerInvariant(), CancellationToken.None));
            Assert.False(await service.VerifyAsync(token, CancellationToken.None));
            await service.ReviewAsync(id, new(true, "Approved for provisioning only"), Guid.NewGuid(), CancellationToken.None);
            await Assert.ThrowsAsync<ValidationException>(() => service.ReviewAsync(id, new(false, "Duplicate review"), Guid.NewGuid(), CancellationToken.None));
            Assert.Equal("Approved", await cn.ExecuteScalarAsync<string>("SELECT StatusCode FROM Core.TenantOnboardingRequest WHERE RequestId=@Id", new { Id = id }));
            Assert.Equal(3, await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Core.TenantOnboardingHistory WHERE RequestId=@Id AND TenantId=@Owner", new { Id = id, Owner = owner }));
            Assert.Equal(before + 1, await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Core.Tenant"));
            var provisioned = await cn.ExecuteScalarAsync<Guid>("SELECT ProvisionedTenantId FROM Core.TenantOnboardingRequest WHERE RequestId=@Id",new { Id=id });
            Assert.Equal("Provisioning",await cn.ExecuteScalarAsync<string>("SELECT StatusCode FROM Core.Tenant WHERE TenantId=@provisioned",new { provisioned }));
            Assert.Equal(0,await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM IAM.[User] WHERE TenantId=@provisioned",new { provisioned }));
            Assert.Equal(provisioned,await service.CompleteRegistryAsync(id,Guid.NewGuid(),CancellationToken.None));
            Assert.Equal(before + 1,await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Core.Tenant"));
            return await Task.FromException<bool>(new RollbackTestException());
        }, CancellationToken.None));
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Core.TenantOnboardingRequest WHERE RequestId IN(@Id,@ExpiredId)", new { Id = id, ExpiredId = expiredId }));
    }

    private sealed class RollbackTestException : Exception;

    private static string Read(string file)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        return File.ReadAllText(Path.Combine(root, file));
    }
}

public sealed class OnboardingSqlFactAttribute : FactAttribute
{
    public OnboardingSqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AMS_ONBOARDING_TEST_SQL")))
            Skip = "Set AMS_ONBOARDING_TEST_SQL to run the rollback-only SQL lifecycle test.";
    }
}
