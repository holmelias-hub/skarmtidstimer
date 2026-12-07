namespace Skarmtidstimer;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Tjänsteläget (skyddat läge) startar ingen WPF-app alls.
        if (Has(args, "--service"))
        {
            Service.TimerService.RunAsService();
            return 0;
        }

        // Automatisk uppdatering och provstart av en ny version: inget fönster.
        if (Has(args, "--uppdatera"))
        {
            int i = Array.FindIndex(args, a => a.Equals("--kalla", StringComparison.OrdinalIgnoreCase));
            return Core.Updater.Run(i >= 0 && i + 1 < args.Length ? args[i + 1] : null);
        }
        if (Has(args, "--kontroll")) return Core.Updater.SelfCheck();

        // Installera (om) .NET Desktop Runtime från Microsoft. Kräver administratör.
        if (Has(args, "--installera-dotnet"))
        {
            var lines = new List<string>();
            bool ok = Core.DotnetRuntime.EnsureAsync(l => { Core.Log.Write(l); lines.Add(l); }, force: true).GetAwaiter().GetResult();
            try { File.WriteAllLines(Path.Combine(Path.GetTempPath(), "Skarmtidstimer-dotnet.log"), lines); } catch { }
            return ok ? 0 : 1;
        }

        var app = new App(args);
        return app.Run();
    }

    private static bool Has(string[] args, string arg) => args.Any(a => a.Equals(arg, StringComparison.OrdinalIgnoreCase));
}
