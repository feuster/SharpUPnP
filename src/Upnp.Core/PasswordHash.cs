using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Upnp.Core;

/// <summary>A password as it may be stored: salted, slow to guess, and not readable back.</summary>
public static class PasswordHash
{
    private const string Kind = "pbkdf2-sha256";
    private const int Iterations = 600_000;

    /// <summary>"pbkdf2-sha256.iterations.salt.hash": no character a command line or unit file takes apart.</summary>
    public static string Create(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        var salt = RandomNumberGenerator.GetBytes(16);
        return string.Join('.', Kind, Iterations.ToString(CultureInfo.InvariantCulture), Convert.ToBase64String(salt),
            Convert.ToBase64String(Derive(password, salt, Iterations)));
    }

    /// <summary>Whether a text is a hash <see cref="Verify"/> understands.</summary>
    public static bool IsValid(string? hash) => TryParse(hash, out _, out _, out _);

    /// <summary>Whether the password is the one the hash was made of.</summary>
    public static bool Verify(string password, string? hash) =>
        TryParse(hash, out var iterations, out var salt, out var expected)
        && CryptographicOperations.FixedTimeEquals(Derive(password, salt, iterations), expected);

    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);

    private static bool TryParse(string? hash, out int iterations, out byte[] salt, out byte[] expected)
    {
        (iterations, salt, expected) = (0, [], []);
        if (hash?.Split('.') is not [Kind, var count, var s, var h]
            || !int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out iterations)
            || iterations is < 100_000 or > 10_000_000)
            return false;
        try
        {
            (salt, expected) = (Convert.FromBase64String(s), Convert.FromBase64String(h));
        }
        catch (FormatException)
        {
            return false;
        }
        return salt.Length >= 16 && expected.Length == 32;
    }
}
