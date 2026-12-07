using System.Runtime.InteropServices;
using Skarmtidstimer.Core;

namespace Skarmtidstimer.Native;

/// <summary>
/// Avgör om barnet använder datorn just nu. Tiden räknas när sessionen är aktiv
/// (inte låst, inte bortkopplad, datorn inte i viloläge) och något av detta gäller:
///   * mus, tangentbord eller handkontroll har använts de senaste 5 minuterna,
///   * ljud har spelats de senaste 5 minuterna (t.ex. en video på YouTube eller SVT Play),
///   * ett program körs i helskärm (spel, video i helskärm, presentation).
/// Viloläge märks genom att programmet inte får några tick – den tiden räknas aldrig.
/// </summary>
internal sealed class ActivityMonitor
{
    public static TimeSpan IdleLimit =>
#if TESTLAGE
        TimeSpan.FromSeconds(30);
#else
        TimeSpan.FromMinutes(5);
#endif

    private readonly AudioMeter _audio = new();
    private readonly uint[] _padPackets = new uint[4];
    private DateTime _lastSoundUtc = DateTime.MinValue;
    private DateTime _lastPadUtc = DateTime.MinValue;
    private DateTime _nextPadPollUtc = DateTime.MinValue;
    private bool _xinputMissing;

    public string LastReason { get; private set; } = "";

    /// <summary>Sessionen är den som används just nu (inte låst och inte bortkopplad).</summary>
    public static bool SessionInUse()
    {
        return IsSessionConnected() && !IsLockedOrSecureDesktop();
    }

    public bool IsActive()
    {
        var now = DateTime.UtcNow;
        if (!SessionInUse()) { LastReason = "låst/bortkopplad"; return false; }

        if (SampleSound()) _lastSoundUtc = now;
        if (now >= _nextPadPollUtc)
        {
            _nextPadPollUtc = now.AddSeconds(1);
            if (SamplePads()) _lastPadUtc = now;
        }

        if (InputIdle() < IdleLimit) { LastReason = "mus/tangentbord"; return true; }
        if (now - _lastPadUtc < IdleLimit) { LastReason = "handkontroll"; return true; }
        if (now - _lastSoundUtc < IdleLimit) { LastReason = "ljud"; return true; }
        if (IsFullScreenAppRunning()) { LastReason = "helskärm"; return true; }
        LastReason = "inaktiv";
        return false;
    }

    // ---------------------------------------------------------------- Inmatning

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    /// <summary>Tid sedan senaste mus- eller tangentbordshändelsen i sessionen.</summary>
    internal static TimeSpan InputIdle()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        uint idleMs = unchecked((uint)Environment.TickCount - info.dwTime);
        return TimeSpan.FromMilliseconds(idleMs);
    }

    // ---------------------------------------------------------------- Handkontroll (XInput)

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_STATE { public uint dwPacketNumber; public ushort wButtons; public byte bLeftTrigger, bRightTrigger; public short sThumbLX, sThumbLY, sThumbRX, sThumbRY; }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState(uint index, out XINPUT_STATE state);

    private bool SamplePads()
    {
        if (_xinputMissing) return false;
        bool changed = false;
        try
        {
            for (uint i = 0; i < 4; i++)
            {
                if (XInputGetState(i, out var s) != 0) continue; // ingen kontroll ansluten
                if (_padPackets[i] != 0 && s.dwPacketNumber != _padPackets[i]) changed = true;
                _padPackets[i] = s.dwPacketNumber;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _xinputMissing = true;
        }
        return changed;
    }

    // ---------------------------------------------------------------- Ljud

    private bool SampleSound()
    {
        float peak = _audio.Peak();
        return peak > 0.001f;
    }

    // ---------------------------------------------------------------- Helskärm

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    private static bool IsFullScreenAppRunning()
    {
        try
        {
            if (SHQueryUserNotificationState(out int s) != 0) return false;
            // 2 = helskärmsprogram, 3 = Direct3D-helskärm (spel), 4 = presentationsläge
            return s is 2 or 3 or 4;
        }
        catch
        {
            return false;
        }
    }

    // ---------------------------------------------------------------- Session

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    private static bool IsSessionConnected()
    {
        const int WTSConnectState = 8, WTSActive = 0;
        try
        {
            if (!WTSQuerySessionInformation(IntPtr.Zero, -1, WTSConnectState, out var buf, out _)) return true;
            try { return Marshal.ReadInt32(buf) == WTSActive; }
            finally { WTSFreeMemory(buf); }
        }
        catch
        {
            return true;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr obj, int index, System.Text.StringBuilder? info, int length, out int needed);

    /// <summary>Låsskärmen (och UAC) visas på ett annat skrivbord som vanliga program inte kommer åt.</summary>
    private static bool IsLockedOrSecureDesktop()
    {
        const uint DESKTOP_READOBJECTS = 0x0001;
        const int UOI_NAME = 2;
        IntPtr d = OpenInputDesktop(0, false, DESKTOP_READOBJECTS);
        if (d == IntPtr.Zero) return true;
        try
        {
            var sb = new System.Text.StringBuilder(64);
            if (!GetUserObjectInformation(d, UOI_NAME, sb, sb.Capacity * 2, out _)) return false;
            return !sb.ToString().Equals("Default", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CloseDesktop(d);
        }
    }
}

/// <summary>Läser ljudnivån på standardhögtalaren (Core Audio). Ger 0 om det inte går.</summary>
internal sealed class AudioMeter
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    private IAudioMeterInformation? _meter;
    private DateTime _nextAttemptUtc = DateTime.MinValue;

    public float Peak()
    {
        try
        {
            // Hämta om standardenheten då och då (t.ex. när hörlurar kopplas in).
            if (_meter is null || DateTime.UtcNow >= _nextAttemptUtc)
            {
                _nextAttemptUtc = DateTime.UtcNow.AddSeconds(30);
                _meter = Open();
            }
            if (_meter is null) return 0;
            if (_meter.GetPeakValue(out float p) != 0) { _meter = null; return 0; }
            return p;
        }
        catch (Exception ex)
        {
            Log.Write("Ljudnivå: " + ex.Message);
            _meter = null;
            return 0;
        }
    }

    private static IAudioMeterInformation? Open()
    {
        const int eRender = 0, eMultimedia = 1, CLSCTX_ALL = 0x17;
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        if (enumerator.GetDefaultAudioEndpoint(eRender, eMultimedia, out var device) != 0 || device is null) return null;
        var iid = typeof(IAudioMeterInformation).GUID;
        if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object o) != 0) return null;
        return o as IAudioMeterInformation;
    }
}
