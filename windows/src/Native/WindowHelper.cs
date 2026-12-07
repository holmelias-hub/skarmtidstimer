using System.Diagnostics;
using System.Text;
using static Skarmtidstimer.Native.NativeMethods;

namespace Skarmtidstimer.Native;

internal sealed record MonitorArea(RECT Bounds, bool IsPrimary);

internal static class WindowHelper
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    /// <summary>Windows tid för dubbelklick (oftast 500 ms).</summary>
    public static int DoubleClickMs
    {
        get { try { return (int)Math.Clamp(GetDoubleClickTime(), 200u, 900u); } catch { return 500; } }
    }

    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
    };

    /// <summary>
    /// Minimerar fönstret som har fokus (om det inte är vårt eller skrivbordet).
    /// Spel i exklusivt helskärmsläge lämnar då oftast helskärmen.
    /// </summary>
    public static void MinimizeForegroundApp()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return;
            GetWindowThreadProcessId(fg, out uint pid);
            if (pid == (uint)Environment.ProcessId) return;
            var sb = new StringBuilder(256);
            GetClassName(fg, sb, sb.Capacity);
            if (ShellClasses.Contains(sb.ToString())) return;
            ShowWindowAsync(fg, SW_MINIMIZE); // asynkront: hänger inte om spelet hänger
            Core.Log.Write($"Minimerade aktivt fönster ({sb}, pid {pid}).");
        }
        catch (Exception ex)
        {
            Core.Log.Write("Kunde inte minimera aktivt fönster: " + ex.Message);
        }
    }

    public static bool IsOurWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    /// <summary>Tar tillbaka fokus även när Windows "foreground lock" annars skulle neka.</summary>
    public static void ForceForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        IntPtr fg = GetForegroundWindow();
        if (fg == hwnd) return;

        uint fgThread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out _);
        uint me = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        try
        {
            ShowWindow(hwnd, SW_SHOW);
            BringWindowToTop(hwnd);
            if (!SetForegroundWindow(hwnd))
            {
                // Reservknep: en simulerad Alt-tryckning låter processen ta fokus.
                keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
                keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                SetForegroundWindow(hwnd);
            }
        }
        finally
        {
            if (attached) AttachThreadInput(me, fgThread, false);
        }
    }

    public static void KeepTopmost(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public static List<MonitorArea> GetMonitors()
    {
        var list = new List<MonitorArea>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(h, ref mi))
                list.Add(new MonitorArea(mi.rcMonitor, (mi.dwFlags & MONITORINFOF_PRIMARY) != 0));
            return true;
        }, IntPtr.Zero);

        if (list.Count == 0)
        {
            // Nödfall: använd WPF:s mått för primärskärmen.
            list.Add(new MonitorArea(new RECT
            {
                Left = 0, Top = 0,
                Right = (int)System.Windows.SystemParameters.PrimaryScreenWidth,
                Bottom = (int)System.Windows.SystemParameters.PrimaryScreenHeight,
            }, true));
        }
        if (!list.Any(m => m.IsPrimary)) list[0] = list[0] with { IsPrimary = true };
        return list;
    }

    public static string Signature(IEnumerable<MonitorArea> monitors) =>
        string.Join(";", monitors.Select(m => $"{m.Bounds}{(m.IsPrimary ? "P" : "")}"));

    public static int CurrentSessionId => Process.GetCurrentProcess().SessionId;
}
