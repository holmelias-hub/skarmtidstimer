using System.Security.Cryptography;
using System.Text.Json;

namespace Skarmtidstimer.Core;

/// <summary>Innehållet i config.json. Lösenordet sparas aldrig i klartext.</summary>
internal sealed class AppConfig
{
    public int Version { get; set; } = 1;
    public string Algorithm { get; set; } = PasswordHasher.AlgorithmName;
    public int Iterations { get; set; }
    public string Salt { get; set; } = "";
    public string Hash { get; set; } = "";
}

internal sealed record ConfigLoadResult(AppConfig? Config, string? Error);

internal static class ConfigStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static string SetPasswordHint =>
#if TESTLAGE
        "Kör \"Skarmtidstimer.exe --set-password\" (testbygget) för att välja ett testlösenord.";
#else
        "Logga in med föräldrakontot och kör \"Skarmtidstimer.exe --set-password\" som administratör.";
#endif

    public static ConfigLoadResult Load()
    {
        string path = AppPaths.ConfigFile;
        string text;
        try
        {
            if (!File.Exists(path))
                return new(null, $"Föräldralösenordet är inte inställt (hittar inte {path}). {SetPasswordHint}");
            text = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            return new(null, $"Kan inte läsa {path}: {ex.Message}");
        }

        AppConfig? cfg;
        try
        {
            cfg = JsonSerializer.Deserialize<AppConfig>(text, Json);
        }
        catch (JsonException)
        {
            return new(null, $"Inställningsfilen {path} är trasig (inte giltig JSON). {SetPasswordHint}");
        }

        string? problem = Validate(cfg);
        return problem is null ? new(cfg, null) : new(null, $"Inställningsfilen {path} är trasig: {problem}. {SetPasswordHint}");
    }

    private static string? Validate(AppConfig? c)
    {
        if (c is null) return "filen är tom";
        if (c.Algorithm != PasswordHasher.AlgorithmName) return $"okänd algoritm \"{c.Algorithm}\"";
        if (c.Iterations < 100_000) return "för få iterationer";
        try
        {
            if (Convert.FromBase64String(c.Salt).Length < 16) return "saltet är för kort";
            if (Convert.FromBase64String(c.Hash).Length != PasswordHasher.HashBytes) return "hashen har fel längd";
        }
        catch (FormatException)
        {
            return "salt eller hash är inte giltig Base64";
        }
        return null;
    }

    public static void Save(AppConfig config)
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        string tmp = AppPaths.ConfigFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(config, Json));
        File.Move(tmp, AppPaths.ConfigFile, overwrite: true);
    }
}

internal static class PasswordHasher
{
    public const string AlgorithmName = "PBKDF2-SHA256";
    public const int HashBytes = 32;
    private const int SaltBytes = 16;
    private const int DefaultIterations = 600_000; // OWASP-rekommendation för PBKDF2-SHA256

    public static AppConfig Create(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, DefaultIterations, HashAlgorithmName.SHA256, HashBytes);
        return new AppConfig
        {
            Iterations = DefaultIterations,
            Salt = Convert.ToBase64String(salt),
            Hash = Convert.ToBase64String(hash),
        };
    }

    public static bool Verify(AppConfig config, string password)
    {
        byte[] salt = Convert.FromBase64String(config.Salt);
        byte[] expected = Convert.FromBase64String(config.Hash);
        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, config.Iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
