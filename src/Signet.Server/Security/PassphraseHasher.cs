using System.Security.Cryptography;
using System.Text;

namespace Signet.Server.Security;

public static class PassphraseHasher
{
    private const string Prefix = "pbkdf2-sha256";
    private const int DefaultIterations = 210_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static string Hash(string passphrase)
    {
        ArgumentException.ThrowIfNullOrEmpty(passphrase);

        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var derived = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase),
            salt,
            DefaultIterations,
            HashAlgorithmName.SHA256,
            HashBytes);

        return $"{Prefix}${DefaultIterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(derived)}";
    }

    public static bool Verify(string? provided, string? storedHash, string? fallbackEnvPassphrase)
    {
        var candidate = provided ?? "";

        if (!string.IsNullOrWhiteSpace(storedHash))
        {
            return VerifyPbkdf2(candidate, storedHash);
        }

        var expected = fallbackEnvPassphrase ?? "";
        var expectedBytes = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var providedBytes = SHA256.HashData(Encoding.UTF8.GetBytes(candidate));
        return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    private static bool VerifyPbkdf2(string candidate, string storedHash)
    {
        var parts = storedHash.Split('$', StringSplitOptions.None);
        if (parts.Length != 4 || !string.Equals(parts[0], Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        if (!int.TryParse(parts[1], out var iterations) || iterations < 10_000 || iterations > 5_000_000)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expectedHash = Convert.FromBase64String(parts[3]);
            if (salt.Length == 0 || expectedHash.Length == 0)
            {
                return false;
            }

            var actualHash = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(candidate),
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                expectedHash.Length);

            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
