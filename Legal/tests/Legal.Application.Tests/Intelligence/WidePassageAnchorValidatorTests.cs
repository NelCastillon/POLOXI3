using Legal.Application.Features.Intelligence;
using Legal.Application.Features.Intelligence.Decision;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class WidePassageAnchorValidatorTests
{
    [Fact]
    public void Exact_visible_quote_preserves_role_and_hashes_full_passage()
    {
        var id = Guid.NewGuid();
        var visible = new Dictionary<Guid, string> { [id] = "The vehicle stopped at the intersection." };
        var result = WidePassageAnchorValidator.Validate(new(id.ToString(), "vehicle stopped", "CONTRADICTS"), visible,
            "The vehicle stopped at the intersection. More text follows.");
        Assert.True(result.IsValid);
        Assert.Equal("CONTRADICTS", result.Role);
        Assert.Equal("vehicle stopped", result.Quote);
        Assert.Equal(64, result.PassageContentHash!.Length);
        Assert.NotEqual(result.PassageContentHash, WidePassageAnchorValidator.Validate(new(id.ToString(), "vehicle stopped", "CONTRADICTS"), visible,
            "The vehicle stopped at the intersection. Different continuation.").PassageContentHash);
    }

    [Fact]
    public void Another_parents_passage_is_not_accepted()
    {
        var id = Guid.NewGuid();
        var result = WidePassageAnchorValidator.Validate(new(id.ToString(), "quoted text", "SUPPORTS"),
            new Dictionary<Guid, string>(), "quoted text");
        Assert.False(result.IsValid);
        Assert.Equal("PASSAGE_NOT_IN_ASSIGNED_PACKET", result.Reason);
    }

    [Theory]
    [InlineData("altered text", "SUPPORTS", "QUOTE_NOT_IN_VISIBLE_PASSAGE")]
    [InlineData("visible text", "UNKNOWN", "INVALID_ROLE")]
    [InlineData("", "SUPPORTS", "QUOTE_MISSING")]
    [InlineData("not visible", "SUPPORTS", "QUOTE_NOT_IN_VISIBLE_PASSAGE")]
    public void Invalid_or_not_visible_quotes_and_roles_are_rejected(string quote, string role, string reason)
    {
        var id = Guid.NewGuid();
        var result = WidePassageAnchorValidator.Validate(new(id.ToString(), quote, role),
            new Dictionary<Guid, string> { [id] = "visible text" }, "visible text not visible");
        Assert.False(result.IsValid);
        Assert.Equal(reason, result.Reason);
    }
}
