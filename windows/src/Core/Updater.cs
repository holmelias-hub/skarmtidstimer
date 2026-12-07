using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Skarmtidstimer.Core;

/// <summary>
/// Automatiska uppdateringar. Körs av den schemalagda aktiviteten "Skarmtidstimer-uppdatering"
/// som SYSTEM (dagligen och vid start): Skarmtidstimer.exe --uppdatera
///
/// 1. Hämtar uppdatering-windows.json från den senaste releasen på GitHub.
/// 2. Kontrollerar signaturen (ECDSA P-256). Bara bygget på GitHub har den privata nyckeln.
/// 3. Väljer den lilla filen (utan inbyggt .NET) när .NET Desktop Runtime finns eller går att installera,
///    annars den stora. En dator med den gamla, stora filen byter till den lilla även utan ny version.
///    Laddar ner den nya exe-filen och kontrollerar SHA-256 mot det signerade värdet.
/// 4. Provstartar den nya filen (--kontroll). Fungerar den inte behålls den gamla.
/// 5. Byter fil. Den nya versionen används från nästa inloggning eller omstart.
/// </summary>
internal static class Updater
{
    public const string DefaultSource =
        "https://github.com/holmelias-hub/skarmtidstimer/releases/latest/download/uppdatering-windows.json";

    private const string ReleasePrefix = "https://github.com/holmelias-hub/skarmtidstimer/releases/download/";

    // Publik nyckel. Den privata finns bara som GitHub Actions-secret UPPDATERING_NYCKEL.
    private const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAETPaRlpr7hMqJZ+dAH2MdFrmJFkLY5xgKI825owzF8zhbhvOl9GvCg8BvdCa1wS/e1ChTtxfRai52ABFHXPwu/Q==";

    public static Version Current =>
        Normalize(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0));

    public static string LogFile => Path.Combine(AppPaths.DataDir, "uppdatering.log");

    /// <summary>Text som signeras i bygget: samma format på båda sidor.</summary>
    public static string SignedText(string version, string sha256) =>
        $"skarmtidstimer-windows|{version}|{sha256.ToLowerInvariant()}";

    /// <summary>0 = klart eller redan senaste, 1 = fel, 2 = underkänd (signatur, kontrollsumma, provstart).</summary>
    public static int Run(string? source)
    {
        if (Units.TestMode)
        {
            Write("Testläget uppdateras inte automatiskt.");
            return 0;
        }
        try
        {
            return RunAsync(source ?? DefaultSource).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Write("Uppdateringen misslyckades: " + ex.Message);
            return 1;
        }
    }

    private static async Task<int> RunAsync(string source)
    {
        string exe = AppPaths.ExePath;
        string dir = Path.GetDirectoryName(exe)!;
        if (!Path.GetFileName(exe).Equals("Skarmtidstimer.exe", StringComparison.OrdinalIgnoreCase))
        {
            Write($"Uppdateringen körs bara från den installerade filen, inte från {exe}.");
            return 1;
        }
        CleanUp(dir);

        var manifest = JsonDocument.Parse(await Fetch(source)).RootElement;
        string version = manifest.GetProperty("version").GetString() ?? "";
        string url = manifest.GetProperty("url").GetString() ?? "";
        string sha = (manifest.GetProperty("sha256").GetString() ?? "").ToLowerInvariant();
        string sig = manifest.GetProperty("signatur").GetString() ?? "";

        if (!Verify(SignedText(version, sha), sig))
        {
            Write($"Underkänd: fel signatur på uppdateringen ({version}). Inget ändrat.");
            return 2;
        }

        // "smal": samma version utan inbyggt .NET (cirka 1 MB i stället för 60 MB). Kräver .NET Desktop Runtime.
        string? smalUrl = null, smalSha = null;
        if (manifest.TryGetProperty("smal", out var smal))
        {
            smalUrl = smal.GetProperty("url").GetString() ?? "";
            smalSha = (smal.GetProperty("sha256").GetString() ?? "").ToLowerInvariant();
            if (!Verify(SignedText(version, smalSha), smal.GetProperty("signatur").GetString() ?? ""))
            {
                Write($"Underkänd: fel signatur på den lilla programfilen ({version}). Inget ändrat.");
                return 2;
            }
        }

        var next = Normalize(Version.Parse(version));
        bool big = IsSelfContainedFile(exe);
        bool migrate = big && smalUrl is not null && next == Current;
        if (next <= Current && !migrate)
        {
            Write($"Senaste versionen ({Current}) är installerad.");
            return 0;
        }
        if (smalUrl is not null && await DotnetRuntime.EnsureAsync(Write))
        {
            url = smalUrl;
            sha = smalSha!;
        }
        else if (migrate)
        {
            Write($"Senaste versionen ({Current}) är installerad, men .NET {DotnetRuntime.Major} saknas – behåller den stora filen.");
            return 0;
        }
        if (!IsLocal(url) && !url.StartsWith(ReleasePrefix, StringComparison.Ordinal))
        {
            Write($"Underkänd: oväntad adress {url}.");
            return 2;
        }
        if (migrate) Write($"Byter till den lilla programfilen (samma version {next}, .NET finns på datorn).");
        else Write($"Ny version {next} finns (installerad {Current}). Hämtar …");
        string ny = Path.Combine(dir, "Skarmtidstimer.ny.exe");
        byte[] data = await Fetch(url);
        if (Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant() != sha)
        {
            Write("Underkänd: kontrollsumman stämmer inte. Inget ändrat.");
            return 2;
        }
        await File.WriteAllBytesAsync(ny, data);

        if (!Probe(ny))
        {
            TryDelete(ny);
            Write("Underkänd: den nya versionen startade inte korrekt. Den gamla behålls.");
            return 2;
        }

        string gammal = Path.Combine(dir, $"Skarmtidstimer.gammal-{DateTime.UtcNow:yyyyMMddHHmmss}.exe");
        File.Move(exe, gammal); // går även när programmet körs
        try
        {
            File.Move(ny, exe);
        }
        catch
        {
            File.Move(gammal, exe);
            throw;
        }
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Skarmtidstimer", writable: true);
            key?.SetValue("DisplayVersion", next.ToString());
        }
        catch { /* bara visning i Inställningar */ }
        Write(migrate ? $"Bytt till den lilla programfilen ({next})." : $"Uppdaterad från {Current} till {next}. Den nya versionen används från nästa inloggning eller omstart.");
        return 0;
    }

    /// <summary>Den gamla, fristående filen har .NET inbyggt och är mycket större.</summary>
    private static bool IsSelfContainedFile(string file)
    {
        try { return new FileInfo(file).Length > 20_000_000; } catch { return false; }
    }

    /// <summary>Körs av den nya filen: 0 om den fungerar och inte är ett testbygge.</summary>
    public static int SelfCheck()
    {
        try
        {
            _ = Units.FullDial;
            _ = AppPaths.DataDir;
            _ = Current;
            return Units.TestMode ? 3 : 0;
        }
        catch
        {
            return 1;
        }
    }

    private static bool Probe(string file)
    {
        try
        {
            var psi = new ProcessStartInfo(file, "--kontroll") { UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            if (!p.WaitForExit(120_000))
            {
                try { p.Kill(); } catch { }
                return false;
            }
            return p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            Write("Provstarten misslyckades: " + ex.Message);
            return false;
        }
    }

    internal static bool Verify(string text, string signatureBase64)
    {
        try
        {
            using var ec = ECDsa.Create();
            ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey), out _);
            return ec.VerifyData(Encoding.UTF8.GetBytes(text), Convert.FromBase64String(signatureBase64), HashAlgorithmName.SHA256);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsLocal(string s) => Path.IsPathFullyQualified(s);

    private static async Task<byte[]> Fetch(string s)
    {
        if (IsLocal(s)) return await File.ReadAllBytesAsync(s);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Skarmtidstimer-uppdatering");
        return await http.GetByteArrayAsync(s);
    }

    private static void CleanUp(string dir)
    {
        TryDelete(Path.Combine(dir, "Skarmtidstimer.ny.exe"));
        foreach (var f in Directory.GetFiles(dir, "Skarmtidstimer.gammal-*.exe")) TryDelete(f); // misslyckas om den körs
    }

    private static void TryDelete(string f)
    {
        try { File.Delete(f); } catch { }
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    private static void Write(string message)
    {
        Log.Write(message);
        try
        {
            var fi = new FileInfo(LogFile);
            if (fi.Exists && fi.Length > 200_000) fi.Delete();
            File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch { }
    }
}
