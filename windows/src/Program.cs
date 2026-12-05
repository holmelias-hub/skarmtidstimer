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

        var app = new App(args);
        return app.Run();
    }

    private static bool Has(string[] args, string arg) => args.Any(a => a.Equals(arg, StringComparison.OrdinalIgnoreCase));
}
