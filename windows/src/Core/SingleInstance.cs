using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Skarmtidstimer.Core;

/// <summary>
/// En instans per Windows-session. En ny instans ber den befintliga att visa
/// huvudfönstret via en named pipe och avslutar sig sedan.
/// </summary>
internal static class SingleInstance
{
#if TESTLAGE
    private const string BaseName = "Skarmtidstimer-test";
#else
    private const string BaseName = "Skarmtidstimer";
#endif

    private static Mutex? _mutex;

    private static string PipeName => $"{BaseName}-{Native.WindowHelper.CurrentSessionId}";

    /// <summary>True om vi är första instansen i den här sessionen.</summary>
    public static bool TryAcquire()
    {
        try
        {
            var m = new Mutex(true, $@"Local\{BaseName}", out bool created);
            if (created)
            {
                _mutex = m; // behåll referensen så länge processen lever
                return true;
            }
            m.Dispose();
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            // Mutexen finns redan men ägs av en process med högre behörighet (skyddat läge).
            return false;
        }
    }

    public static bool SignalExisting(int timeoutMs)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(timeoutMs);
            using var w = new StreamWriter(client) { AutoFlush = true };
            w.WriteLine("show");
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("Kunde inte kontakta befintlig instans: " + ex.Message);
            return false;
        }
    }

    public static void StartServer(Action onShow)
    {
        var t = new Thread(() => ServerLoop(onShow)) { IsBackground = true, Name = "Skarmtidstimer-pipe" };
        t.Start();
    }

    private static void ServerLoop(Action onShow)
    {
        while (true)
        {
            try
            {
                var security = new PipeSecurity();
                // Även en vanlig användare ska kunna be en instans i skyddat läge (SYSTEM) att visa sig.
                security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                    PipeAccessRights.ReadWrite, AccessControlType.Allow));
                security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    PipeAccessRights.FullControl, AccessControlType.Allow));
                if (WindowsIdentity.GetCurrent().User is { } me)
                    security.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.FullControl, AccessControlType.Allow));

                using var server = NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, security);
                server.WaitForConnection();
                using var r = new StreamReader(server);
                string? line = r.ReadLine();
                if (line == "show") onShow();
            }
            catch (Exception ex)
            {
                Log.Write("Pipe-server: " + ex.Message);
                Thread.Sleep(2000);
            }
        }
    }
}
