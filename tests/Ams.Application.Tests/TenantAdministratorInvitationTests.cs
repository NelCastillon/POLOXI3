using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Ams.Application.Features.Tenants;
using Ams.Infrastructure.Services;
using Xunit;

namespace Ams.Application.Tests;

public sealed class TenantAdministratorInvitationTests
{
    [Theory]
    [InlineData("short1!A", false)]
    [InlineData("OnlyLettersPassword", false)]
    [InlineData("SecurePassword42!", true)]
    public void PasswordPolicyMatchesAuthentication(string password, bool expected)
        => Assert.Equal(expected, AuthenticationPassword.IsStrong(password));

    [Fact]
    public void PasswordHashUsesSaltAndProductionPbkdf2()
    {
        var first = AuthenticationPassword.Create("SecurePassword42!");
        var second = AuthenticationPassword.Create("SecurePassword42!");
        Assert.NotEqual(first.Salt, second.Salt);
        Assert.NotEqual(first.Hash, second.Hash);
        Assert.Equal(Convert.FromBase64String(first.Hash), Rfc2898DeriveBytes.Pbkdf2("SecurePassword42!", Convert.FromBase64String(first.Salt), 210_000, HashAlgorithmName.SHA256, 32));
        Assert.Throws<ValidationException>(() => AuthenticationPassword.Create("weak"));
    }

    [Fact]
    public void TokenHashIsCaseIndependentAndDoesNotExposeToken()
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        Assert.Equal(TenantProvisioningService.HashToken(token), TenantProvisioningService.HashToken(token.ToLowerInvariant()));
        Assert.NotEqual(token, TenantProvisioningService.HashToken(token));
    }

    [Fact]
    public void ConfirmationAndTokenFormatAreValidated()
    {
        var request = new AcceptTenantAdministratorInvitationRequest(new string('A',64), "SecurePassword42!", "DifferentPassword42!");
        Assert.Throws<ValidationException>(() => Validator.ValidateObject(request, new(request), true));
        request = request with { Token = new string('Z',64), ConfirmPassword = request.Password };
        Assert.Throws<ValidationException>(() => Validator.ValidateObject(request, new(request), true));
    }
}
