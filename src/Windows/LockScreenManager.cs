using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Skarmtidstimer.Core;
using Skarmtidstimer.Native;

namespace Skarmtidstimer.Windows;

/// <summary>
/// Visar slutrutan på alla skärmar, håller den överst med fokus, följer
/// skärmändringar och styr tangentbordshooken (bara aktiv medan rutan visas).
/// </summary>
internal sealed class LockScreenManager
{
    private readonly List<LockWindow> _windows = new();
    private readonly DispatcherTimer _guard = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(400) };
    private string _signature = "";

    public bool IsShown { get; private set; }

    /// <summary>
    /// Föräldern har angett rätt lösenord (argument: 0 = lås upp, &gt;0 = extra tid, -1 = resten av dagen).
    /// Returnerar ett felmeddelande om upplåsningen misslyckades.
    /// </summary>
    public Func<int, string?>? Unlock { get; set; }

    /// <summary>Slutrutan erbjuder extra tid i stället för vanlig upplåsning (dagsgräns).</summary>
    public bool OfferExtraTime { get; set; }

    public LockScreenManager()
    {
        _guard.Tick += (_, _) => Guard();
    }

    public void Show()
    {
        if (IsShown) return;
        IsShown = true;
        Log.Write("Slutrutan visas.");

        // Försök få spel i exklusivt helskärmsläge att släppa skärmen först.
        WindowHelper.MinimizeForegroundApp();
        KeyboardBlocker.Enable();
        try
        {
            Rebuild();
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            _guard.Start();
            Guard();
        }
        catch
        {
            Hide();
            throw;
        }
    }

    public void Hide()
    {
        if (!IsShown) return;
        IsShown = false;
        try
        {
            _guard.Stop();
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            foreach (var w in _windows) { w.AllowClose = true; w.Close(); }
            _windows.Clear();
            _signature = "";
        }
        finally
        {
            KeyboardBlocker.Disable(); // släpps alltid
            Log.Write("Slutrutan stängd.");
        }
    }

    private void OnDisplayChanged(object? sender, EventArgs e) =>
        Application.Current?.Dispatcher.BeginInvoke(() => { if (IsShown) Rebuild(); });

    /// <summary>Ett fönster per skärm. Körs igen när en skärm kopplas in/ur eller upplösningen ändras.</summary>
    private void Rebuild()
    {
        var monitors = WindowHelper.GetMonitors();
        _signature = WindowHelper.Signature(monitors);
        var primaryMonitor = monitors.First(m => m.IsPrimary);

        var primary = _windows.FirstOrDefault(w => w.IsPrimary);
        foreach (var w in _windows.Where(w => !w.IsPrimary).ToList())
        {
            w.AllowClose = true;
            w.Close();
            _windows.Remove(w);
        }

        if (primary is null)
        {
            primary = new LockWindow(true, primaryMonitor.Bounds) { OfferExtraTime = OfferExtraTime };
            primary.UnlockRequested += OnUnlockRequested;
            primary.Deactivated += (_, _) => Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Input, Guard);
            _windows.Add(primary);
            primary.Show();
        }
        else
        {
            primary.Place(primaryMonitor.Bounds);
        }

        foreach (var m in monitors.Where(m => !m.IsPrimary))
        {
            var w = new LockWindow(false, m.Bounds);
            w.Activated += (_, _) => Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Input, Guard);
            _windows.Add(w);
            w.Show();
        }
        Log.Write($"Slutrutan på {monitors.Count} skärm(ar): {_signature}");
    }

    private void Guard()
    {
        if (!IsShown) return;
        try
        {
            if (WindowHelper.Signature(WindowHelper.GetMonitors()) != _signature)
            {
                Rebuild();
            }

            foreach (var w in _windows)
            {
                if (!w.IsPlacedCorrectly()) w.Place(GetBounds(w));
                WindowHelper.KeepTopmost(w.Handle);
            }

            // Ta tillbaka fokus direkt om något annat fönster fått det.
            var primary = _windows.FirstOrDefault(w => w.IsPrimary);
            if (primary is not null && NativeMethods.GetForegroundWindow() != primary.Handle)
            {
                WindowHelper.ForceForeground(primary.Handle);
                primary.Activate();
            }

            if (!KeyboardBlocker.IsActive) KeyboardBlocker.Enable();
        }
        catch (Exception ex)
        {
            Log.Write("Guard: " + ex.Message);
        }
    }

    private static NativeMethods.RECT GetBounds(LockWindow w)
    {
        var monitors = WindowHelper.GetMonitors();
        if (w.IsPrimary) return monitors.First(m => m.IsPrimary).Bounds;
        // Sekundära fönster byggs om vid ändringar; behåll nuvarande läge.
        NativeMethods.GetWindowRect(w.Handle, out var r);
        return monitors.Select(m => m.Bounds).FirstOrDefault(b => b.Left == r.Left && b.Top == r.Top, r);
    }

    private void OnUnlockRequested(LockWindow w, int minutes)
    {
        string? error = Unlock?.Invoke(minutes);
        if (error is not null) w.ShowMessage(error);
    }
}
