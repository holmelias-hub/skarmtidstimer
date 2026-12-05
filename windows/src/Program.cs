namespace Skarmtidstimer;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Tjänsteläget (skyddat läge) startar ingen WPF-app alls.
        if (args.Any(a => a.Equals("--service", StringComparison.OrdinalIgnoreCase)))
        {
            Service.TimerService.RunAsService();
            return 0;
        }

        var app = new App(args);
        return app.Run();
    }
}
