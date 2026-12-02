namespace Skarmtidstimer.Core;

internal static class AppPaths
{
#if TESTLAGE
    // Testläget använder en egen mapp så att det inte rör den riktiga installationen.
    public static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Skarmtidstimer-test");
#else
    // C:\ProgramData\Skarmtidstimer
    public static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Skarmtidstimer");
#endif

    public static string ConfigFile => Path.Combine(DataDir, "config.json");
    public static string StateFile => Path.Combine(DataDir, "state.json");

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Skarmtidstimer.exe");
}

internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                string file = Path.Combine(Path.GetTempPath(), "Skarmtidstimer.log");
                var fi = new FileInfo(file);
                if (fi.Exists && fi.Length > 1_000_000) fi.Delete();
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{Environment.ProcessId}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Loggning får aldrig krascha programmet.
        }
    }
}
