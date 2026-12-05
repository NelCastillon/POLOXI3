using System.Text.RegularExpressions;

namespace Ams.Application.Common.Validation;

public static partial class ContactValueFormatter
{
    public static string? Email(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var email = value.Trim();
        if (!new AmsEmailAddressAttribute().IsValid(email)) return email;
        var at = email.LastIndexOf('@');
        return email[..(at + 1)] + email[(at + 1)..].ToLowerInvariant();
    }

    public static string? Phone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var phone = value.Trim();
        if (!new AmsPhoneAttribute().IsValid(phone)) return phone;
        var extension = ExtensionRegex().Match(phone);
        var number = extension.Success ? phone[..extension.Index].Trim() : phone;
        var digits = new string(number.Where(char.IsAsciiDigit).ToArray());
        var suffix = extension.Success ? $" x{extension.Groups[1].Value}" : string.Empty;
        if (digits.Length == 10 && !number.StartsWith('+'))
            return $"({digits[..3]}) {digits[3..6]}-{digits[6..]}{suffix}";
        if (digits.Length == 11 && digits[0] == '1')
            return $"+1 ({digits[1..4]}) {digits[4..7]}-{digits[7..]}{suffix}";
        return number + suffix;
    }

    [GeneratedRegex(@"\s*(?:x|ext\.?|extension)\s*(\d{1,6})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex ExtensionRegex();
}
