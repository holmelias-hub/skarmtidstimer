using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Skarmtidstimer.Core;
using Skarmtidstimer.Native;
using Skarmtidstimer.Windows;

namespace Skarmtidstimer;

/// <summary>
/// Startpunkt för det grafiska programmet.
/// Argument:
///   (inga)          visa huvudfönstret
///   --autostart     start vid inloggning (standardläge), dolt om ingen timer är igång
///   --session-ui    startad av tjänsten i skyddat läge, i övrigt som --autostart
///   --set-password  välj föräldralösenord (kräver administratör i release)
///   --init-state    skapa en giltig usage.json (används av installationen)
///   --koppla [KOD] [--konton namn1,namn2] [--namn Datornamn]
///                   koppla datorn till telefonappen (kräver administratör i release);
///                   med KOD sker det utan fönster (exitkod 0 = klart)
///   --avkoppla      ta bort kopplingen till telefonappen
///   --avinstallera  avinstallera (från Inställningar → Appar)
///   --uppdatera [--kalla FIL/URL]  hämta och installera en ny version (schemalagd aktivitet, SYSTEM)
///   --kontroll      provstart av en nedladdad version (exitkod 0 = fungerar)
///   --installera-dotnet  installera (om) .NET Desktop Runtime från Microsoft
/// Heter filen något med "Setup" (Skarmtidstimer-Setup.exe) visas installationsguiden.
/// </summary>
internal sealed class App : Application
{
    private readonly string[] _args;
    private TimerController? _timer;
    private MainWindow? _main;
    private MiniTimerWindow? _mini;
    private WarningWindow? _warning;
    private readonly LockScreenManager _lock = new();

    public App(string[] args)
    {
        _args = args;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Resources.MergedDictionaries.Add((ResourceDictionary)LoadComponent(
            new Uri("/Skarmtidstimer;component/Styles.xaml", UriKind.Relative)));

        // Tangentbordshooken ska alltid släppas, även vid fel.
        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            KeyboardBlocker.Disable();
            Log.Write("Ohanterat fel: " + e.ExceptionObject);
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => KeyboardBlocker.Disable();
        Exit += (_, _) => KeyboardBlocker.Disable();
    }

    private bool Has(string arg) => _args.Any(a => a.Equals(arg, StringComparison.OrdinalIgnoreCase));

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (SetupRunner.IsSetupFile) { RunSetup(); return; }
        if (Has("--avinstallera")) { RunUninstall(); return; }
        if (Has("--set-password")) { RunSetPassword(); return; }
        if (Has("--init-state")) { RunInitState(); return; }
        if (Has("--koppla")) { RunPair(); return; }
        if (Has("--avkoppla")) { RunUnpair(); return; }

        bool background = Has("--autostart") || Has("--session-ui");

        // Startad av en äldre instans efter en uppdatering: vänta tills den har avslutats.
        if (int.TryParse(ArgAfter("--vanta-pa"), out int oldPid))
        {
            try { using var old = Process.GetProcessById(oldPid); old.WaitForExit(20_000); } catch { /* redan borta */ }
        }

#if !TESTLAGE
        // Skyddat läge: bara instansen som tjänsten startar får räkna ned. En instans som
        // användaren startar via genvägen ber bara den befintliga att visa sitt fönster.
        if (!Has("--session-ui") && Service.TimerService.IsInstalled())
        {
            if (!SingleInstance.SignalExisting(8000))
            {
                MessageBox.Show("Skärmtidstimer startar automatiskt i skyddat läge. Vänta en stund och försök igen.",
                    "Skärmtidstimer", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            Shutdown();
            return;
        }
#endif

        // I skyddat läge garanterar tjänsten en instans per session. Mutexen hoppas över
        // där, så att ett barn inte kan "ockupera" den i förväg och hindra start.
        if (!Has("--session-ui") && !SingleInstance.TryAcquire())
        {
            if (!background) SingleInstance.SignalExisting(3000);
            Shutdown();
            return;
        }

        Log.Write($"Startar ({string.Join(' ', _args)}), session {WindowHelper.CurrentSessionId}, admin={IsAdmin()}, testläge={Units.TestMode}");

        _timer = new TimerController();
        _main = new MainWindow(_timer);
        _mini = new MiniTimerWindow();
        _mini.OpenRequested += ShowMain;
        _mini.ClickRequested += ShowToilet;
        _lock.Unlock = UnlockFromLockScreen;
        _timer.Tick += OnTick;
        _timer.WarningDue += ShowWarning;
        _timer.FinalWarningDue += ShowFinalWarning;

        SingleInstance.StartServer(() => Dispatcher.BeginInvoke(ShowMain));
        _timer.Begin();
        WatchForUpdate();

        if (!background && !_lock.IsShown) ShowMain();
    }

    private void OnTick()
    {
        if (_timer is null || _main is null || _mini is null) return;

        if (_timer.IsExpired)
        {
            if (!_lock.IsShown)
            {
                _warning?.Close();
                _toiletWindow?.Close();
                PasswordDialog.Current?.Close();
                _main.Hide();
                _mini.Hide();
                _lock.Show();
            }
            return;
        }

        if (_lock.IsShown) _lock.Hide();

        if (_timer.Budget is not null)
        {
            _mini.Update(_timer);
            if (!_mini.IsVisible) _mini.Show();
        }
        else if (_mini.IsVisible)
        {
            _mini.Hide();
        }
        _main.Refresh();
    }

    private string? UnlockFromLockScreen(bool emergency)
    {
        try
        {
#if TESTLAGE
            if (emergency) { _timer?.Budget?.EmergencyTime(); return null; }
#endif
            return _timer?.Budget?.Unlock();
        }
        catch (Exception ex)
        {
            Log.Write("Upplåsning kunde inte sparas: " + ex);
            return $"Lösenordet stämde, men tiden kunde inte sparas ({ex.Message}). Kontrollera behörigheten på {BudgetStore.FilePath}.";
        }
    }

    private void ShowWarning()
    {
        if (_timer is null || _lock.IsShown) return;
        _warning?.Close();
        _warning = new WarningWindow(_timer.DialFraction);
        _warning.Closed += (_, _) => _warning = null;
        _warning.Show();
        Log.Write("Förvarning visad.");
        Buzzer.Play();
        _mini?.Blink(TimeSpan.FromSeconds(10));
    }

    private void ShowFinalWarning()
    {
        if (_timer is null || _lock.IsShown) return;
        Log.Write("Sista varningen: 30 sekunder kvar.");
        Buzzer.Play();
        _mini?.Blink(_timer.Remaining);
    }

    // ---- Ny version ----

    private (long, DateTime, DateTime)? _exeStamp;

    private static (long, DateTime, DateTime)? ExeStamp()
    {
        try
        {
            var fi = new FileInfo(AppPaths.ExePath);
            return fi.Exists ? (fi.Length, fi.CreationTimeUtc, fi.LastWriteTimeUtc) : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// Den automatiska uppdateringen byter programfilen medan programmet körs. Utan omstart skulle den
    /// gamla versionen köras tills barnet loggar ut, vilket kan dröja länge om datorn bara går i viloläge.
    /// </summary>
    private void WatchForUpdate()
    {
        _exeStamp = ExeStamp();
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Units.TestMode ? 5 : 30) };
        t.Tick += (_, _) =>
        {
            var now = ExeStamp();
            if (now is null || _exeStamp is null || now == _exeStamp) return;
            // Inte mitt i slutrutan, en lösenordsfråga eller toabesöksrutan – försök igen om en stund.
            if (_lock.IsShown || PasswordDialog.Current is not null || _toiletWindow is not null || _warning is not null) return;
            t.Stop();
            RestartAfterUpdate();
        };
        t.Start();
    }

    private void RestartAfterUpdate()
    {
        string version;
        try
        {
            var v = FileVersionInfo.GetVersionInfo(AppPaths.ExePath);
            version = $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}";
        }
        catch { version = "?"; }
        Log.Write($"Ny programfil installerad (version {version}, den här är {Updater.Current}) – startar om.");
        try
        {
            // Skyddat läge: tjänsten startar den nya filen inom några sekunder när den här avslutas.
            if (!Has("--session-ui"))
                Process.Start(new ProcessStartInfo(AppPaths.ExePath) { UseShellExecute = false, ArgumentList = { "--autostart", "--vanta-pa", Environment.ProcessId.ToString() } });
        }
        catch (Exception ex)
        {
            Log.Write("Kunde inte starta den nya versionen: " + ex.Message);
            return; // fortsätt med den gamla hellre än att lämna datorn utan timer
        }
        KeyboardBlocker.Disable();
        Shutdown();
    }

    private ToiletWindow? _toiletWindow;

    /// <summary>Barnet klickade på mini-timern: erbjud toabesök (bara med dagsgräns från telefonen).</summary>
    private void ShowToilet()
    {
        if (_timer?.Budget is not { } budget || _mini is null || _lock.IsShown) return;
        Log.Write("Mini-timern klickad – visar toabesöksrutan.");
        _toiletWindow?.Close();
        var w = new ToiletWindow(budget, _mini);
        w.Closed += (_, _) => { if (_toiletWindow == w) _toiletWindow = null; OnTick(); };
        _toiletWindow = w;
        w.Show();
        w.Activate();
    }

    private void ShowMain()
    {
        if (_main is null) return;
        if (_lock.IsShown) return; // slutrutan har företräde
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
        WindowHelper.ForceForeground(new WindowInteropHelper(_main).Handle);
    }

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Write("Fel i UI-tråden: " + e.Exception);
        if (_lock.IsShown)
        {
            // Fortsätt köra – en krasch här skulle låsa upp datorn.
            e.Handled = true;
            return;
        }
        KeyboardBlocker.Disable();
        e.Handled = true;
    }

    // ---- Hjälplägen ----

    private void RunSetPassword()
    {
#if !TESTLAGE
        if (!IsAdmin())
        {
            // Starta om med administratörsbehörighet (UAC-fråga).
            try
            {
                Process.Start(new ProcessStartInfo(AppPaths.ExePath, "--set-password") { UseShellExecute = true, Verb = "runas" });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                MessageBox.Show("Lösenordet kan bara ändras av en administratör.", "Skärmtidstimer",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            Shutdown();
            return;
        }
#endif
        var w = new SetPasswordWindow();
        bool ok = w.ShowDialog() == true;
        Shutdown(ok ? 0 : 1);
    }

    private string? ArgAfter(string name)
    {
        int i = Array.FindIndex(_args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < _args.Length && !_args[i + 1].StartsWith("--", StringComparison.Ordinal) ? _args[i + 1] : null;
    }

    private bool EnsureAdmin(string what)
    {
#if !TESTLAGE
        if (!IsAdmin())
        {
            try
            {
                Process.Start(new ProcessStartInfo(AppPaths.ExePath, string.Join(' ', _args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)))
                    { UseShellExecute = true, Verb = "runas" });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                MessageBox.Show($"{what} kan bara göras av en administratör.", "Skärmtidstimer",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return false;
        }
#endif
        return true;
    }

    private async void RunSetup()
    {
        if (!EnsureAdmin("Installationen")) { Shutdown(1); return; }
        if (Has("--tyst"))
        {
            // Utan fönster (för tester och fjärrinstallation):
            //   Skarmtidstimer-Setup.exe --tyst [--barn namn1,namn2] [--kod KOD] [--lage Skyddat]
            var children = (ArgAfter("--barn") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var lines = new List<string>();
            int code;
            try
            {
                code = await SetupRunner.InstallAsync(children, ArgAfter("--kod"),
                    string.Equals(ArgAfter("--lage"), "Skyddat", StringComparison.OrdinalIgnoreCase), l => { lock (lines) lines.Add(l); });
            }
            catch (Exception ex)
            {
                lines.Add("FEL: " + ex.Message);
                code = 1;
            }
            try { File.WriteAllLines(SetupRunner.LogFile, lines); } catch { }
            Shutdown(code);
            return;
        }
        var w = new InstallWindow();
        w.Closed += (_, _) => Shutdown(w.ExitCode);
        w.Show();
    }

    private void RunUninstall()
    {
        if (!EnsureAdmin("Avinstallationen")) { Shutdown(1); return; }
        try { SetupRunner.StartUninstall(); }
        catch (Exception ex)
        {
            MessageBox.Show("Avinstallationen kunde inte startas: " + ex.Message, "Skärmtidstimer", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        Shutdown(0);
    }

    private async void RunPair()
    {
        if (!EnsureAdmin("Kopplingen")) { Shutdown(1); return; }
        var accounts = new List<string>();
        foreach (var name in (ArgAfter("--konton") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var sid = DeviceConfig.ToSid(name);
            if (sid is null) Log.Write($"Kontot {name} finns inte – hoppas över.");
            else accounts.Add(sid);
        }

        string? code = ArgAfter("--koppla");
        if (code is not null)
        {
            string? error = await Pairing.PairAsync(code, ArgAfter("--namn") ?? Environment.MachineName, accounts);
            if (error is not null) Log.Write("--koppla: " + error);
            Shutdown(error is null ? 0 : 1);
            return;
        }
        var w = new PairWindow(accounts);
        Shutdown(w.ShowDialog() == true ? 0 : 1);
    }

    private void RunUnpair()
    {
        if (!EnsureAdmin("Att ta bort kopplingen")) { Shutdown(1); return; }
        try
        {
            if (File.Exists(DeviceConfig.FilePath)) File.Delete(DeviceConfig.FilePath);
            Log.Write("Kopplingen till telefonappen borttagen.");
            Shutdown(0);
        }
        catch (Exception ex)
        {
            Log.Write("--avkoppla misslyckades: " + ex);
            Shutdown(1);
        }
    }

    private void RunInitState()
    {
        int code = 0;
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            StateStore.EnsureInitialized();
        }
        catch (Exception ex)
        {
            Log.Write("--init-state misslyckades: " + ex);
            code = 1;
        }
        Shutdown(code);
    }

    private static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator) || id.IsSystem;
    }
}
