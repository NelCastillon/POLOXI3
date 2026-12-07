using Xunit;

namespace Ams.Application.Tests;

public sealed class PoloxiSearchContextTests
{
    [Fact]
    public void SearchPage_UsesAuthenticatedContextInsteadOfEmptyTenantPlaceholders()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var page = File.ReadAllText(Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "Intelligence", "IntelligenceSearchPoloxi.razor"));
        Assert.Contains("@inject CurrentUserContext CurrentUser", page, StringComparison.Ordinal);
        Assert.Contains("await CurrentUser.RequireAsync()", page, StringComparison.Ordinal);
        Assert.Contains("if (context.TenantId == Guid.Empty || context.UserId == Guid.Empty) return;", page, StringComparison.Ordinal);
        Assert.Contains("IntelligentSearchUsingPoloxiAsync(new(context.TenantId, context.UserId,", page, StringComparison.Ordinal);
        Assert.DoesNotContain("new(Guid.Empty, Guid.Empty,", page, StringComparison.Ordinal);
    }

    [Fact]
    public void WideSearchAndClarification_UseAuthenticatedContext()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var page = File.ReadAllText(Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "Intelligence", "IntelligenceSearchPoloxiWide.razor"));
        Assert.Contains("@inject CurrentUserContext CurrentUser", page, StringComparison.Ordinal);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(page, @"await CurrentUser\.RequireAsync\(\)").Count);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(page, @"if \(context\.TenantId == Guid\.Empty \|\| context\.UserId == Guid\.Empty\) return;").Count);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(page, @"IntelligentSearchWideDynamicAsync\(new\(context\.TenantId, context\.UserId,").Count);
        Assert.DoesNotContain("new(Guid.Empty, Guid.Empty,", page, StringComparison.Ordinal);
        Assert.Contains("ParentWideExecutionId = parentExecutionId", page, StringComparison.Ordinal);
    }
}
