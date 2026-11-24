using System.Security.Cryptography;
using System.Text;

namespace Legal.Application.Features.Intelligence.Decision;

public sealed record WideAnchorValidationResult(bool IsValid, string? Reason, string? Role, string? Quote, string? PassageContentHash);

public static class WidePassageAnchorValidator
{
    public static WideAnchorValidationResult Validate(WideProposedAnchor anchor, IReadOnlyDictionary<Guid, string> visiblePassages, string? fullPassageText)
    {
        if (!Guid.TryParse(anchor.PassageId?.Trim(), out var id) || !visiblePassages.TryGetValue(id, out var visible))
            return new(false, "PASSAGE_NOT_IN_ASSIGNED_PACKET", null, null, null);
        var role = anchor.Role?.Trim().ToUpperInvariant();
        if (role is not ("SUPPORTS" or "CONTRADICTS" or "CONTEXT"))
            return new(false, "INVALID_ROLE", null, null, null);
        if (string.IsNullOrWhiteSpace(anchor.Quote))
            return new(false, "QUOTE_MISSING", null, null, null);
        var quote = anchor.Quote.Trim();
        if (quote.Length > 1000 || !visible.Contains(quote, StringComparison.Ordinal))
            return new(false, "QUOTE_NOT_IN_VISIBLE_PASSAGE", null, null, null);
        if (string.IsNullOrEmpty(fullPassageText))
            return new(false, "PASSAGE_TEXT_UNAVAILABLE", null, null, null);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullPassageText)));
        return new(true, null, role, quote, hash);
    }
}
