using System.Security.Cryptography;

namespace Fruvi.Infrastructure.Security;

public static class PasswordHasher
{
    private const int Iterations = 600_000; // OWASP 2023+ para PBKDF2-SHA256
    private const string CurrentVersion = "v2";
    private const int SaltSize = 16;
    private const int KeySize = 32;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);
        return $"{CurrentVersion}.{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(key)}";
    }

    /// <summary>Hash antigo (v1 ou menos iteracoes): regravar no proximo login bem-sucedido.</summary>
    public static bool NeedsRehash(string storedHash)
    {
        var parts = (storedHash ?? string.Empty).Split('.');
        return parts.Length != 4 || parts[0] != CurrentVersion || !int.TryParse(parts[1], out var it) || it < Iterations;
    }

    public static bool Verify(string password, string storedHash)
    {
        if (string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(storedHash)) return false;
        var parts = storedHash.Split('.');
        if (parts.Length != 4 || parts[0] is not ("v1" or "v2")) return false;
        if (!int.TryParse(parts[1], out var iterations) || iterations < 10_000) return false;

        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expectedKey = Convert.FromBase64String(parts[3]);
            var actualKey = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expectedKey.Length);
            return CryptographicOperations.FixedTimeEquals(actualKey, expectedKey);
        }
        catch
        {
            return false;
        }
    }
}
