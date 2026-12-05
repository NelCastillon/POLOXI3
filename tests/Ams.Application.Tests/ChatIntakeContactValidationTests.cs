using System.ComponentModel.DataAnnotations;
using Ams.Application.Features.ChatIntake;
using Xunit;

namespace Ams.Application.Tests;

public sealed class ChatIntakeContactValidationTests
{
    [Theory]
    [InlineData(null, "Sanchez", false)]
    [InlineData("Juan", null, false)]
    [InlineData("Juan", "Sanchez", true)]
    public void Contact_RequiresBothNameComponents(string? first, string? last, bool valid)
    {
        var contact = new ChatIntakeContact { FirstName = first, LastName = last };
        Assert.Equal(valid, Validator.TryValidateObject(contact, new ValidationContext(contact), [], true));
    }

    [Fact]
    public void Contact_RejectsDatabaseLengthOverflowAndInvalidEmail()
    {
        var contact = new ChatIntakeContact { FirstName = new string('x', 101), LastName = "Sanchez", Email = "invalid" };
        var errors = new List<ValidationResult>();
        Assert.False(Validator.TryValidateObject(contact, new ValidationContext(contact), errors, true));
        Assert.Contains(errors, error => error.MemberNames.Contains(nameof(contact.FirstName)));
        Assert.Contains(errors, error => error.MemberNames.Contains(nameof(contact.Email)));
    }
}
