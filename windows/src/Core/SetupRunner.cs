using System.Diagnostics;
using System.Text;

namespace Skarmtidstimer.Core;

/// <summary>
/// Installationen från en enda fil: samma exe-fil heter Skarmtidstimer-Setup.exe i releasen.
/// Installationsskripten ligger inbyggda i exe-filen och körs med de val som görs i guiden.
/// </summary>
internal static class SetupRunner
{
    public static bool IsSetupFile =>
        Path.GetFileNameWithoutExtension(AppPaths.ExePath).Contains("setup", StringComparison.OrdinalIgnoreCase);

    public static string InstalledExe =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Skarmtidstimer", "Skarmtidstimer.exe");

    public static string LogFile => Path.Combine(Path.GetTempPath(), "Skarmtidstimer-installation.log");

    public static string? InstalledVersion
    {
        get
        {
            try
            {
                if (!File.Exists(InstalledExe)) return null;
                var v = FileVersionInfo.GetVersionInfo(InstalledExe);
                return $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}";
            }
            catch { return "?"; }
        }
    }

    public static string ThisVersion => Updater.Current.ToString();

    /// <summary>Packar upp skripten (och vid installation den här exe-filen) i en ny mapp.</summary>
    public static string Extract(bool withExe)
    {
        string dir = Path.Combine(Path.GetTempPath(), "Skarmtidstimer-setup-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(dir, "verktyg"));
        foreach (var (res, rel) in new[] { ("installera.ps1", "installera.ps1"), ("avinstallera.ps1", "avinstallera.ps1"), ("barnkonton.ps1", @"verktyg\barnkonton.ps1") })
        {
            using var s = typeof(SetupRunner).Assembly.GetManifestResourceStream(res)
                ?? throw new InvalidOperationException($"{res} saknas i programfilen.");
            using var f = File.Create(Path.Combine(dir, rel));
            s.CopyTo(f);
        }
        if (withExe)
        {
            Directory.CreateDirectory(Path.Combine(dir, @"publicerat\Release"));
            string target = Path.Combine(dir, @"publicerat\Release\Skarmtidstimer.exe");
            // Setup-filen har .NET inbyggt och bär med sig den lilla programfilen (som kräver .NET Desktop Runtime).
            using var app = typeof(SetupRunner).Assembly.GetManifestResourceStream("app.exe");
            if (app is null) File.Copy(AppPaths.ExePath, target);
            else
            {
                using var f = File.Create(target);
                app.CopyTo(f);
            }
        }
        return dir;
    }

    private static string Q(string s) => "'" + s.Replace("'", "''") + "'";

    /// <summary>Konton som kan vara barnens: aktiva lokala konton utan administratörsrätt.</summary>
    public static async Task<List<string>> ChildCandidatesAsync()
    {
        string dir = Extract(withExe: false);
        try
        {
            var lines = new List<string>();
            int code = await RunPowerShellAsync(
                $". {Q(Path.Combine(dir, @"verktyg\barnkonton.ps1"))}; Get-Barnkandidater | ForEach-Object {{ $_.Name }}", lines.Add);
            return code == 0 ? lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).ToList() : new List<string>();
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    /// <summary>Setup-filen innehåller den lilla programfilen, som kräver .NET Desktop Runtime.</summary>
    public static bool CarriesSmallApp => typeof(SetupRunner).Assembly.GetManifestResourceInfo("app.exe") is not null;

    public static async Task<int> InstallAsync(IReadOnlyList<string> children, string? code, bool protectedMode, Action<string> output)
    {
        if (CarriesSmallApp && !await DotnetRuntime.EnsureAsync(output))
        {
            output($"FEL: .NET {DotnetRuntime.Major} Desktop Runtime behövs. Kontrollera internet och försök igen.");
            return 1;
        }
        string dir = Extract(withExe: true);
        try
        {
            var sb = new StringBuilder("& ").Append(Q(Path.Combine(dir, "installera.ps1")));
            sb.Append(protectedMode ? " -Lage Skyddat" : " -Lage Standard");
            sb.Append(children.Count > 0 ? " -Barnkonton @(" + string.Join(",", children.Select(Q)) + ")" : " -HoppaOverBarnkonton");
            sb.Append(string.IsNullOrWhiteSpace(code) ? " -HoppaOverKoppling" : " -Kopplingskod " + Q(code.Trim()));
            return await RunPowerShellAsync(sb.ToString(), output);
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    /// <summary>Avinstallationen frågar i ett eget PowerShell-fönster.</summary>
    public static void StartUninstall()
    {
        string dir = Extract(withExe: false);
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = true };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
                     $"& {Q(Path.Combine(dir, "avinstallera.ps1"))}; Read-Host 'Tryck Enter för att stänga'" })
            psi.ArgumentList.Add(a);
        Process.Start(psi);
    }

    private static async Task<int> RunPowerShellAsync(string script, Action<string> output)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        string full = "[Console]::OutputEncoding = [Text.Encoding]::UTF8; $ProgressPreference = 'SilentlyContinue'; "
                      + "try { " + script + "; exit 0 } catch { Write-Output ('FEL: ' + $_.Exception.Message); exit 1 }";
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", full })
            psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) output(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) output(e.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        await p.WaitForExitAsync();
        return p.ExitCode;
    }

    private static void TryDeleteDir(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { }
    }
}
