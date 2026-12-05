using System.ComponentModel.DataAnnotations;
using Ams.Application.Common.Validation;
using Ams.Application.Features.ChatIntake;
using Xunit;

namespace Ams.Application.Tests;

public sealed class ContactValueFormatterTests
{
    [Theory]
    [InlineData(" User@EXAMPLE.COM ", "User@example.com")]
    [InlineData("", null)]
    [InlineData("invalid email", "invalid email")]
    public void Email_NormalizesOnlyDomainAndWhitespace(string value, string? expected)
        => Assert.Equal(expected, ContactValueFormatter.Email(value));

    [Theory]
    [InlineData("4155550123", "(415) 555-0123")]
    [InlineData("+14155550123", "+1 (415) 555-0123")]
    [InlineData("4155550123 ext. 12", "(415) 555-0123 x12")]
    [InlineData("+44 20 7946 0958", "+44 20 7946 0958")]
    [InlineData("bad phone", "bad phone")]
    public void Phone_FormatsRecognizedNumbersWithoutInventingCountry(string value, string expected)
        => Assert.Equal(expected, ContactValueFormatter.Phone(value));

    [Theory]
    [InlineData("not-an-email", "4155550123", false)]
    [InlineData("a@localhost", "4155550123", false)]
    [InlineData("a@example.com", "abc123", false)]
    [InlineData("a@example.com", "123", false)]
    [InlineData("a@example.com", "+44 20 7946 0958", true)]
    [InlineData(null, null, true)]
    public void InlineReview_UsesEnterpriseValidation(string? email, string? phone, bool valid)
    {
        var review = new ChatIntakeInlineReview { BusinessName = "Insured", Email = email, Phone = phone };
        Assert.Equal(valid, Validator.TryValidateObject(review, new ValidationContext(review), [], true));
    }
}
