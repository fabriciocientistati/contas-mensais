using System.Security.Cryptography;

namespace ContasMensais.API.Services;

public class PasswordHasher
{
    private const int Iterations = 600_000;
    public static bool Valid(string? password) => password is { Length: >= 12 and <= 128 } &&
        !string.IsNullOrWhiteSpace(password);

    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Derive(password, salt, Iterations);
        return $"PBKDF2-SHA256.{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(key)}";
    }

    public bool Verify(string password, string? stored)
    {
        var parts = stored?.Split('.');
        if (parts is not { Length: 4 } || parts[0] != "PBKDF2-SHA256" ||
            !int.TryParse(parts[1], out var iterations) || iterations is < 100_000 or > 2_000_000)
        {
            // Mesmo custo para usuário inexistente.
            _ = Derive(password, new byte[16], Iterations);
            return false;
        }
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            return salt.Length == 16 && expected.Length == 32 &&
                CryptographicOperations.FixedTimeEquals(Derive(password, salt, iterations), expected);
        }
        catch (FormatException) { return false; }
    }

    public static bool NeedsUpgrade(string stored) => stored.StartsWith("PBKDF2-SHA256.100000.", StringComparison.Ordinal);
    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);
}
