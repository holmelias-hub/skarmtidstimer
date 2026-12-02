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
///   --init-state    skapa en giltig state.json (används av installationen)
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

        if (Has("--set-password")) { RunSetPassword(); return; }
        if (Has("--init-state")) { RunInitState(); return; }

        bool background = Has("--autostart") || Has("--session-ui");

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
        _lock.Unlock = UnlockFromLockScreen;
        _timer.Tick += OnTick;
        _timer.WarningDue += ShowWarning;

        SingleInstance.StartServer(() => Dispatcher.BeginInvoke(ShowMain));
        _timer.Begin();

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
                PasswordDialog.Current?.Close();
                _main.Hide();
                _mini.Hide();
                _lock.Show();
            }
            return;
        }

        if (_lock.IsShown) _lock.Hide();

        bool active = _timer.State.Status is TimerStatus.Running or TimerStatus.Paused;
        if (active)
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

    private string? UnlockFromLockScreen()
    {
        try
        {
            _timer?.Stop();
            return null;
        }
        catch (Exception ex)
        {
            Log.Write("Upplåsning kunde inte sparas: " + ex);
            return $"Lösenordet stämde, men sluttiden kunde inte sparas ({ex.Message}). Kontrollera behörigheten på {AppPaths.StateFile}.";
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
