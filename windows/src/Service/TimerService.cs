using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using Skarmtidstimer.Core;

namespace Skarmtidstimer.Service;

/// <summary>
/// Skyddat läge: en Windows-tjänst (LocalSystem) som startar Skärmtidstimer i
/// varje inloggad användares session, med SYSTEM-behörighet. Barnen kan då inte
/// avsluta programmet i Aktivitetshanteraren, och tjänsten startar om det inom
/// några sekunder om det ändå skulle försvinna.
/// </summary>
internal sealed class TimerService : ServiceBase
{
    public const string Name = "Skarmtidstimer";

    private readonly object _sync = new();
    private readonly Dictionary<int, Process> _children = new();
    private readonly Dictionary<int, DateTime> _lastLaunch = new();
    private readonly HashSet<int> _loggingOff = new();
    private Timer? _timer;

    public TimerService()
    {
        ServiceName = Name;
        CanStop = true;
        CanShutdown = true;
        CanHandleSessionChangeEvent = true;
        AutoLog = true;
    }

    public static void RunAsService() => Run(new TimerService());

    public static bool IsInstalled()
    {
        try
        {
            return ServiceController.GetServices().Any(s => s.ServiceName.Equals(Name, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    protected override void OnStart(string[] args)
    {
        Log.Write("Tjänsten startar.");
        _timer = new Timer(_ => Check(), null, TimeSpan.Zero, TimeSpan.FromSeconds(3));
    }

    protected override void OnStop() => StopAll();
    protected override void OnShutdown() => StopAll();

    protected override void OnSessionChange(SessionChangeDescription d)
    {
        lock (_sync)
        {
            switch (d.Reason)
            {
                case SessionChangeReason.SessionLogoff:
                    _loggingOff.Add(d.SessionId);
                    Kill(d.SessionId);
                    break;
                case SessionChangeReason.SessionLogon:
                    _loggingOff.Remove(d.SessionId);
                    _lastLaunch.Remove(d.SessionId);
                    break;
            }
        }
        Check();
    }

    private void StopAll()
    {
        _timer?.Dispose();
        lock (_sync)
        {
            foreach (int id in _children.Keys.ToList()) Kill(id);
        }
        Log.Write("Tjänsten stoppad.");
    }

    private void Kill(int sessionId)
    {
        if (_children.Remove(sessionId, out var p))
        {
            try { if (!p.HasExited) p.Kill(); } catch { /* redan borta */ }
            p.Dispose();
        }
    }

    private void Check()
    {
        lock (_sync)
        {
            try
            {
                foreach (int session in SessionNative.SessionsWithUser())
                {
                    if (_loggingOff.Contains(session)) continue;
                    if (_children.TryGetValue(session, out var p))
                    {
                        bool alive;
                        try { alive = !p.HasExited; } catch { alive = false; }
                        if (alive) continue;
                        Log.Write($"Session {session}: Skärmtidstimer har avslutats (kod {SafeExit(p)}) – startar om.");
                        _children.Remove(session);
                        p.Dispose();
                    }

                    if (_lastLaunch.TryGetValue(session, out var last) && DateTime.UtcNow - last < TimeSpan.FromSeconds(5))
                        continue; // undvik snabb omstartsloop
                    _lastLaunch[session] = DateTime.UtcNow;

                    var child = SessionNative.LaunchInSession(session, AppPaths.ExePath, "--session-ui");
                    if (child is not null) _children[session] = child;
                }
            }
            catch (Exception ex)
            {
                Log.Write("Tjänst, Check: " + ex);
            }
        }
    }

    private static string SafeExit(Process p)
    {
        try { return p.ExitCode.ToString(); } catch { return "?"; }
    }
}

internal static class SessionNative
{
    private const uint TOKEN_ASSIGN_PRIMARY = 0x0001, TOKEN_DUPLICATE = 0x0002, TOKEN_QUERY = 0x0008,
                       TOKEN_ADJUST_DEFAULT = 0x0080, TOKEN_ADJUST_SESSIONID = 0x0100, MAXIMUM_ALLOWED = 0x02000000;
    private const int SecurityImpersonation = 2, TokenPrimary = 1, TokenSessionId = 12;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const int WTSActive = 0, WTSDisconnected = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct WTS_SESSION_INFO { public int SessionId; public IntPtr pWinStationName; public int State; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSEnumerateSessions(IntPtr hServer, int reserved, int version, out IntPtr info, out int count);
    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(int sessionId, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int impersonation, int type, out IntPtr newToken);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetTokenInformation(IntPtr token, int infoClass, ref int info, int length);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUser(IntPtr token, string? application, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string? currentDirectory,
        ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInformation);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>Sessioner (utom session 0) där en användare är inloggad.</summary>
    public static List<int> SessionsWithUser()
    {
        var result = new List<int>();
        if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out IntPtr ptr, out int count)) return result;
        try
        {
            int size = Marshal.SizeOf<WTS_SESSION_INFO>();
            for (int i = 0; i < count; i++)
            {
                var s = Marshal.PtrToStructure<WTS_SESSION_INFO>(ptr + i * size);
                if (s.SessionId == 0 || (s.State != WTSActive && s.State != WTSDisconnected)) continue;
                if (WTSQueryUserToken(s.SessionId, out IntPtr userToken))
                {
                    CloseHandle(userToken);
                    result.Add(s.SessionId);
                }
            }
        }
        finally
        {
            WTSFreeMemory(ptr);
        }
        return result;
    }

    /// <summary>Startar exe-filen som SYSTEM på användarens skrivbord i angiven session.</summary>
    public static Process? LaunchInSession(int sessionId, string exe, string arguments)
    {
        IntPtr own = IntPtr.Zero, dup = IntPtr.Zero, env = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(),
                    TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ASSIGN_PRIMARY | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID, out own))
                throw new Win32Exception();
            if (!DuplicateTokenEx(own, MAXIMUM_ALLOWED, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out dup))
                throw new Win32Exception();
            int sid = sessionId;
            if (!SetTokenInformation(dup, TokenSessionId, ref sid, sizeof(int)))
                throw new Win32Exception();

            // Använd tjänstens egen miljö (inte användarens), så att .NET packar upp sina
            // filer i en mapp som barnen inte kan skriva i (DOTNET_BUNDLE_EXTRACT_BASE_DIR).
            env = BuildEnvironmentBlock();

            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = @"winsta0\default" };
            var cmd = new StringBuilder($"\"{exe}\" {arguments}");
            if (!CreateProcessAsUser(dup, exe, cmd, IntPtr.Zero, IntPtr.Zero, false, CREATE_UNICODE_ENVIRONMENT, env,
                    Path.GetDirectoryName(exe), ref si, out var pi))
                throw new Win32Exception();

            CloseHandle(pi.hThread);
            try
            {
                var p = Process.GetProcessById(pi.dwProcessId);
                Log.Write($"Startade Skärmtidstimer i session {sessionId} (pid {pi.dwProcessId}).");
                return p;
            }
            finally
            {
                CloseHandle(pi.hProcess);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Kunde inte starta i session {sessionId}: {ex.Message}");
            return null;
        }
        finally
        {
            if (env != IntPtr.Zero) Marshal.FreeHGlobal(env);
            if (dup != IntPtr.Zero) CloseHandle(dup);
            if (own != IntPtr.Zero) CloseHandle(own);
        }
    }

    private static IntPtr BuildEnvironmentBlock()
    {
        var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
            vars[(string)e.Key] = (string?)e.Value ?? "";
        if (!vars.ContainsKey("DOTNET_BUNDLE_EXTRACT_BASE_DIR"))
            vars["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(AppPaths.DataDir, "runtime");

        var sb = new StringBuilder();
        foreach (var kv in vars) sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        sb.Append('\0');
        return Marshal.StringToHGlobalUni(sb.ToString());
    }
}
