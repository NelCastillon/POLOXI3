using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;

namespace Ams.Application;

public static class AuthenticationPassword
{
    public static bool IsStrong(string? password) => password is { Length: >= 12 and <= 256 } &&
        password.Any(char.IsUpper) && password.Any(char.IsLower) && password.Any(char.IsDigit) &&
        password.Any(ch => !char.IsLetterOrDigit(ch));

    public static byte[] Hash(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, 210_000, HashAlgorithmName.SHA256, 32);

    public static (string Hash, string Salt) Create(string password)
    {
        if (!IsStrong(password)) throw new ValidationException("Password must be 12–256 characters and include uppercase, lowercase, number, and symbol characters.");
        var salt = RandomNumberGenerator.GetBytes(16);
        return (Convert.ToBase64String(Hash(password, salt)), Convert.ToBase64String(salt));
    }
}
