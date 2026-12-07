namespace Skarmtidstimer.Core;

/// <summary>
/// Tidsenheter. I testläget (Debug-bygget) är en "minut" en sekund, så att
/// allt – urtavla, förvarning, slutruta – går att prova på kort tid.
/// </summary>
internal static class Units
{
#if TESTLAGE
    public static readonly bool TestMode = true;
    public static readonly TimeSpan One = TimeSpan.FromSeconds(1);
    public static readonly string Plural = "sekunder";
    public static readonly string Singular = "sekund";
    public static readonly string Short = "s";
#else
    public static readonly bool TestMode = false;
    public static readonly TimeSpan One = TimeSpan.FromMinutes(1);
    public static readonly string Plural = "minuter";
    public static readonly string Singular = "minut";
    public static readonly string Short = "min";
#endif

    /// <summary>Hela urtavlan motsvarar 60 enheter.</summary>
    public static TimeSpan FullDial => One * 60;

    /// <summary>Förvarning när 5 enheter återstår.</summary>
    public static TimeSpan WarningAt => One * 5;

    /// <summary>Sista varningen (ljud och blinkande mini-timer) 30 sekunder före slut, 2 s i testläget.</summary>
    public static TimeSpan FinalWarningAt => TimeSpan.FromSeconds(TestMode ? 2 : 30);

    /// <summary>Toabesök: timern pausas i högst 5 enheter …</summary>
    public static TimeSpan ToiletPause => One * 5;

    /// <summary>… och efter 1 enhet avslutar mus eller tangentbord pausen.</summary>
    public static TimeSpan ToiletGrace => One;

    /// <summary>Antal toabesök per dag och dator.</summary>
    public const int ToiletPerDay = 2;

    /// <summary>"4:59" – minuter och sekunder, avrundat uppåt.</summary>
    public static string MinSec(TimeSpan t)
    {
        int s = Math.Max(0, (int)Math.Ceiling(t.TotalSeconds));
        return $"{s / 60}:{s % 60:00}";
    }

    public const int MinAmount = 1;
    public const int MaxAmount = 240;

    public static TimeSpan FromAmount(int amount) => One * amount;

    public static string Count(int n) => n == 1 ? $"1 {Singular}" : $"{n} {Plural}";

    /// <summary>Text till föräldern, t.ex. "23 minuter kvar".</summary>
    public static string Remaining(TimeSpan t)
    {
        if (TestMode)
            return $"{Count((int)Math.Ceiling(t.TotalSeconds))} kvar";
        if (t >= TimeSpan.FromMinutes(1))
            return $"{Count((int)Math.Ceiling(t.TotalMinutes))} kvar";
        int s = (int)Math.Ceiling(t.TotalSeconds);
        return s == 1 ? "1 sekund kvar" : $"{s} sekunder kvar";
    }

    /// <summary>Kort text för mini-timern, t.ex. "23 min" eller "0:45".</summary>
    public static string Compact(TimeSpan t)
    {
        if (TestMode)
            return $"{(int)Math.Ceiling(t.TotalSeconds)} s";
        if (t >= TimeSpan.FromMinutes(1))
            return $"{(int)Math.Ceiling(t.TotalMinutes)} min";
        return $"0:{(int)Math.Ceiling(t.TotalSeconds):00}";
    }
}
