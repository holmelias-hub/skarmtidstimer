using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Skarmtidstimer.Core;

/// <summary>
/// Programmet kräver .NET Desktop Runtime. Installationen (och en gång uppdateringen på datorer som
/// hade den gamla, fristående filen) lägger in den från Microsoft. Sedan håller Microsoft Update den
/// uppdaterad – installera.ps1 slår på "uppdateringar för andra Microsoft-produkter".
///
/// Filen hämtas enligt Microsofts versionslista, och installeras bara om kontrollsumman stämmer och
/// filen är signerad av Microsoft (Authenticode).
/// </summary>
internal static class DotnetRuntime
{
    public const int Major = 10;

    private const string Metadata = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json";
    private const string FileName = "windowsdesktop-runtime-win-x64.exe";

    private static string SharedDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared");

    /// <summary>Både .NET Runtime och Desktop Runtime (WPF) i rätt huvudversion finns.</summary>
    public static bool IsInstalled => Has("Microsoft.NETCore.App") && Has("Microsoft.WindowsDesktop.App");

    private static bool Has(string framework)
    {
        try
        {
            var dir = Path.Combine(SharedDir, framework);
            return Directory.Exists(dir) && Directory.GetDirectories(dir, $"{Major}.*").Length > 0;
        }
        catch { return false; }
    }

    /// <summary>Installerar om det behövs (eller alltid med force). True om den finns efteråt.</summary>
    public static async Task<bool> EnsureAsync(Action<string> log, bool force = false)
    {
        if (IsInstalled && !force)
        {
            log($".NET {Major} Desktop Runtime finns redan.");
            return true;
        }
        string? file = null;
        try
        {
            log($"Hämtar .NET {Major} Desktop Runtime från Microsoft …");
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Skarmtidstimer-installation");
            var meta = JsonDocument.Parse(await http.GetStringAsync(Metadata)).RootElement;
            var release = meta.GetProperty("releases")[0].GetProperty("windowsdesktop");
            string version = release.GetProperty("version").GetString() ?? "?";
            var entry = release.GetProperty("files").EnumerateArray()
                .First(f => f.GetProperty("name").GetString() == FileName);
            string url = entry.GetProperty("url").GetString()!;
            string hash = entry.GetProperty("hash").GetString()!.ToLowerInvariant();
            if (!url.StartsWith("https://", StringComparison.Ordinal)) throw new InvalidOperationException("Oväntad adress: " + url);

            byte[] data = await http.GetByteArrayAsync(url);
            if (Convert.ToHexString(SHA512.HashData(data)).ToLowerInvariant() != hash)
                throw new InvalidOperationException("Kontrollsumman stämmer inte med Microsofts versionslista.");

            string dir = Path.Combine(Path.GetTempPath(), "Skarmtidstimer-dotnet-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            file = Path.Combine(dir, FileName);
            await File.WriteAllBytesAsync(file, data);
            if (!SignedByMicrosoft(file)) throw new InvalidOperationException("Filen är inte signerad av Microsoft.");
            log($"Version {version} hämtad, signerad av Microsoft. Installerar …");

            var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "/install", "/quiet", "/norestart" }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            await p.WaitForExitAsync();
            // 3010/1641 = klart men kräver omstart, 1638 = en nyare version finns redan.
            if (p.ExitCode is not (0 or 3010 or 1641 or 1638))
                throw new InvalidOperationException($"Microsofts installationsprogram avslutades med kod {p.ExitCode}.");
            log(IsInstalled ? $".NET {Major} Desktop Runtime {version} är installerad." : $".NET {Major} hittas inte efter installationen.");
            return IsInstalled;
        }
        catch (Exception ex)
        {
            log($".NET {Major} kunde inte installeras: {ex.Message}");
            return IsInstalled && !force;
        }
        finally
        {
            if (file is not null) try { Directory.Delete(Path.GetDirectoryName(file)!, recursive: true); } catch { }
        }
    }

    // ---------------------------------------------------------------- Authenticode

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref WINTRUST_DATA data);

    /// <summary>Giltig Authenticode-signatur och utfärdad till Microsoft Corporation.</summary>
    internal static bool SignedByMicrosoft(string path)
    {
        IntPtr pathPtr = Marshal.StringToCoTaskMemUni(path);
        IntPtr filePtr = IntPtr.Zero;
        try
        {
            var fi = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = pathPtr };
            filePtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            Marshal.StructureToPtr(fi, filePtr, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,      // WTD_UI_NONE
                dwUnionChoice = 1,   // WTD_CHOICE_FILE
                pFile = filePtr,
            };
            if (WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, ref data) != 0) return false;

#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return cert.Subject.Contains("O=Microsoft Corporation", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (filePtr != IntPtr.Zero) Marshal.FreeCoTaskMem(filePtr);
            Marshal.FreeCoTaskMem(pathPtr);
        }
    }
}
